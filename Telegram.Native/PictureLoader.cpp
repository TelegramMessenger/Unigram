#include "pch.h"
#include "PictureLoader.h"
#if __has_include("PictureLoader.g.cpp")
#include "PictureLoader.g.cpp"
#endif

#include "BufferSurface.h"
#include "CachedVideoAnimation.h"
#include "Direct2DDevice.h"
#include "RichMathSurface.h"
#include "DirectTextLayout.h"
#include "Helpers/BlurHelper.h"
#include "Controls/RenderCallback.h"

#include <algorithm>
#include <cmath>
#include <dxgi1_4.h>

using namespace winrt::UIComposition;
using namespace winrt::GraphicsDirectX;

namespace winrt::Telegram::Native::implementation
{
    using RenderCallback = winrt::Telegram::Native::Controls::implementation::RenderCallback;

    namespace
    {
        // Animations for each work item: a screenful is a handful of items, and one slow decode
        // holds up few others.
        constexpr size_t c_batch = 16;

        // What a profile photo's thumbnail is blurred by, at its own size.
        constexpr float c_thumbnailBlur = 3;

        int64_t Now()
        {
            LARGE_INTEGER value;
            QueryPerformanceCounter(&value);
            return value.QuadPart;
        }

        int64_t Frequency()
        {
            static const int64_t s_frequency = []
            {
                LARGE_INTEGER value;
                QueryPerformanceFrequency(&value);
                return value.QuadPart;
            }();

            return s_frequency;
        }

        uint32_t ToKey(Windows::UI::Color color)
        {
            return (color.A << 24) | (color.R << 16) | (color.G << 8) | color.B;
        }

        // A frame at the middle of the surface's square, cut to it if it is larger.
        void Place(winrt::Windows::Storage::Streams::IBuffer const& source, int32_t width, int32_t height, winrt::Windows::Storage::Streams::IBuffer const& target, int32_t side)
        {
            auto const from = source.data();
            auto const to = target.data();

            memset(to, 0, static_cast<size_t>(side) * side * 4);

            auto const columns = std::min(width, side);
            auto const rows = std::min(height, side);
            auto const fromX = (width - columns) / 2;
            auto const fromY = (height - rows) / 2;
            auto const toX = (side - columns) / 2;
            auto const toY = (side - rows) / 2;

            for (int32_t row = 0; row < rows; row++)
            {
                memcpy(to + (static_cast<size_t>(toY + row) * side + toX) * 4, from + (static_cast<size_t>(fromY + row) * width + fromX) * 4, static_cast<size_t>(columns) * 4);
            }
        }

        // The video decoder pads a frame's width to a multiple of 16 and scales the whole frame with
        // it, so a frame that fits the square comes back up to 16 pixels larger. It is scaled back
        // into the square, not cut: being less than twice the size, one bilinear sample a pixel does.
        void Shrink(winrt::Windows::Storage::Streams::IBuffer const& source, int32_t width, int32_t height, winrt::Windows::Storage::Streams::IBuffer const& target, int32_t side)
        {
            auto const from = source.data();
            auto const to = target.data();

            memset(to, 0, static_cast<size_t>(side) * side * 4);

            auto const scale = std::min(side / static_cast<double>(width), side / static_cast<double>(height));
            auto const columns = std::clamp(static_cast<int32_t>(std::lround(width * scale)), 1, side);
            auto const rows = std::clamp(static_cast<int32_t>(std::lround(height * scale)), 1, side);
            auto const toX = (side - columns) / 2;
            auto const toY = (side - rows) / 2;
            auto const stepX = width / static_cast<double>(columns);
            auto const stepY = height / static_cast<double>(rows);

            for (int32_t row = 0; row < rows; row++)
            {
                auto const y = std::clamp((row + 0.5) * stepY - 0.5, 0.0, height - 1.0);
                auto const y0 = static_cast<int32_t>(y);
                auto const y1 = std::min(y0 + 1, height - 1);
                auto const fy = static_cast<uint32_t>((y - y0) * 256);
                auto const top = from + static_cast<size_t>(y0) * width * 4;
                auto const bottom = from + static_cast<size_t>(y1) * width * 4;
                auto out = to + (static_cast<size_t>(toY + row) * side + toX) * 4;

                for (int32_t column = 0; column < columns; column++)
                {
                    auto const x = std::clamp((column + 0.5) * stepX - 0.5, 0.0, width - 1.0);
                    auto const x0 = static_cast<int32_t>(x);
                    auto const x1 = std::min(x0 + 1, width - 1) * 4;
                    auto const fx = static_cast<uint32_t>((x - x0) * 256);

                    for (int32_t channel = 0; channel < 4; channel++)
                    {
                        auto const a = top[x0 * 4 + channel] * (256 - fx) + top[x1 + channel] * fx;
                        auto const b = bottom[x0 * 4 + channel] * (256 - fx) + bottom[x1 + channel] * fx;
                        *out++ = static_cast<uint8_t>((a * (256 - fy) + b * fy + 32768) >> 16);
                    }
                }
            }
        }

        // A file that is all there. The decoder reads it itself, from FilePath: these calls only
        // say where it is and how much it may read, as LocalFileSource does.
        struct FileVideoSource : winrt::implements<FileVideoSource, winrt::Telegram::Native::IVideoAnimationSource>
        {
            explicit FileVideoSource(winrt::hstring const& path)
                : m_path(path)
            {
                WIN32_FILE_ATTRIBUTE_DATA data{};
                if (GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data))
                {
                    m_size = (static_cast<int64_t>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
                }
            }

            void SeekCallback(int64_t offset) noexcept
            {
                m_offset = offset;
            }

            void ReadCallback(int64_t count, int64_t, int64_t& bytesRead) noexcept
            {
                bytesRead = count;
            }

            winrt::hstring FilePath() const { return m_path; }
            int64_t FileSize() const noexcept { return m_size; }
            int64_t Offset() const noexcept { return m_offset; }
            int64_t Id() const noexcept { return 0; }

        private:
            winrt::hstring m_path;
            int64_t m_size = 0;
            int64_t m_offset = 0;
        };
    }

    PictureLoader::PictureLoader(winrt::com_ptr<Direct2DDevice> const& device, winrt::UIXaml::UIElement const& element)
        : m_owner(device)
        , m_element(element)
        , m_queue(winrt::UIDispatching::DispatcherQueue::GetForCurrentThread())
        , m_compositor(device->m_compositor)
        , m_device(device->CreateGraphicsDevice())
        , m_signal(CreateEventW(nullptr, FALSE, FALSE, nullptr))
    {
        m_work = CreateThreadpoolWork(&PictureLoader::OnWork, this, nullptr);
        m_supported = m_device != nullptr && m_work != nullptr;

        if (m_supported)
        {
            m_deviceReplaced = m_device.RenderingDeviceReplaced({ get_weak(), &PictureLoader::OnRenderingDeviceReplaced });

            // A raw pointer, which Close takes back. Without Unigram's Microsoft.ui.xaml.dll, and on
            // UWP, the frame is a work item of the UI thread's instead.
            m_callback = RenderCallback::SetHandler(m_element, winrt::UIDispatching::DispatcherQueueHandler{ this, &PictureLoader::OnRender });
        }
    }

    PictureLoader::~PictureLoader()
    {
        Close();
    }

    void PictureLoader::Close()
    {
        if (m_closed.exchange(true))
        {
            return;
        }

        SetEvent(m_signal.get());

        if (m_thread.joinable())
        {
            m_thread.join();
        }

        if (m_work)
        {
            WaitForThreadpoolWorkCallbacks(m_work, TRUE);
            CloseThreadpoolWork(m_work);
            m_work = nullptr;
        }

        if (m_callback)
        {
            try
            {
                RenderCallback::SetHandler(m_element, nullptr);
            }
            catch (...)
            {
                // The window is closing, and the element with it.
            }
        }

        for (auto& [id, user] : m_users)
        {
            Forget(user);
        }

        m_users.clear();
        m_waiting.clear();
        m_due.clear();
        m_loading.clear();
        m_decoded.clear();
        m_loaded.clear();
        m_newMasks.clear();
        m_newPictures.clear();
        m_starting.clear();
        m_masks.clear();

        if (m_device)
        {
            m_device.RenderingDeviceReplaced(m_deviceReplaced);
            m_owner->ReleaseGraphicsDevice(m_device);
            m_device = nullptr;
        }

        m_element = nullptr;
    }

#pragma region Visuals

    uint64_t PictureLoader::Create(uint64_t id)
    {
        if (!m_supported || m_closed)
        {
            return 0;
        }

        Remove(id);

        auto visual = m_compositor.CreateSpriteVisual();
        m_users.emplace(id, User{ visual });

        return reinterpret_cast<uint64_t>(winrt::detach_abi(visual.as<Visual>()));
    }

    std::shared_ptr<PictureLoader::Picture> PictureLoader::Describe(Kind kind, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size)
    {
        auto picture = std::make_shared<Picture>();
        picture->kind = kind;
        picture->shape = shape;
        picture->radius = shape == Telegram::Native::PictureShape::Tail ? 0 : cornerRadius;
        picture->size = size;
        picture->scale = m_scale;
        picture->side = static_cast<int32_t>(std::lround(size * m_scale));
        return picture;
    }

    void PictureLoader::SetPhoto(uint64_t id, hstring const& filePath, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size)
    {
        if (size <= 0 || filePath.empty())
        {
            return Clear(id);
        }

        auto picture = Describe(Kind::Photo, shape, cornerRadius, size);
        picture->path = filePath;
        picture->key = L"p|" + std::wstring(filePath)
            + L"|" + std::to_wstring(static_cast<int32_t>(shape))
            + L"|" + std::to_wstring(picture->radius)
            + L"|" + std::to_wstring(picture->side);

        Set(id, picture);
    }

    void PictureLoader::SetThumbnail(uint64_t id, int64_t key, array_view<uint8_t const> data, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size)
    {
        if (size <= 0 || data.empty())
        {
            return Clear(id);
        }

        auto picture = Describe(Kind::Thumbnail, shape, cornerRadius, size);
        picture->key = L"t|" + std::to_wstring(key)
            + L"|" + std::to_wstring(static_cast<int32_t>(shape))
            + L"|" + std::to_wstring(picture->radius)
            + L"|" + std::to_wstring(picture->side);

        // Copied only when nobody shows it yet.
        if (m_pictures.find(picture->key) == m_pictures.end())
        {
            picture->data.assign(data.begin(), data.end());
        }

        Set(id, picture);
    }

    void PictureLoader::SetText(uint64_t id, hstring const& text, double fontSize, int32_t fontWeight, double marginTop, double marginBottom, Windows::UI::Color topColor, Windows::UI::Color bottomColor, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size)
    {
        if (size <= 0)
        {
            return Clear(id);
        }

        auto picture = Describe(Kind::Text, shape, cornerRadius, size);
        picture->text = text;
        picture->family = m_family;
        picture->fontSize = static_cast<float>(fontSize);
        picture->weight = fontWeight;
        picture->marginTop = static_cast<float>(marginTop);
        picture->marginBottom = static_cast<float>(marginBottom);
        picture->top = topColor;
        picture->bottom = bottomColor;
        picture->key = L"x|" + std::wstring(text)
            + L"|" + std::wstring(m_family)
            + L"|" + std::to_wstring(fontSize)
            + L"|" + std::to_wstring(fontWeight)
            + L"|" + std::to_wstring(marginTop)
            + L"|" + std::to_wstring(marginBottom)
            + L"|" + std::to_wstring(ToKey(topColor))
            + L"|" + std::to_wstring(ToKey(bottomColor))
            + L"|" + std::to_wstring(static_cast<int32_t>(shape))
            + L"|" + std::to_wstring(picture->radius)
            + L"|" + std::to_wstring(picture->side);

        Set(id, picture);
    }

    void PictureLoader::SetOutline(uint64_t id, int64_t key, hstring const& svgPath, int32_t width, int32_t height, int32_t size)
    {
        if (size <= 0 || width <= 0 || height <= 0 || svgPath.empty())
        {
            return Clear(id);
        }

        auto picture = Describe(Kind::Outline, Telegram::Native::PictureShape::Rounded, 0, size);
        picture->text = svgPath;
        picture->width = width;
        picture->height = height;
        picture->key = L"o|" + std::to_wstring(key)
            + L"|" + std::to_wstring(width)
            + L"|" + std::to_wstring(height)
            + L"|" + std::to_wstring(picture->side);

        Set(id, picture);
    }

    void PictureLoader::Set(uint64_t id, std::shared_ptr<Picture> const& wanted)
    {
        auto found = m_users.find(id);
        if (found == m_users.end() || m_closed)
        {
            return;
        }

        auto& user = found->second;
        auto picture = wanted;

        if (auto known = m_pictures.find(wanted->key); known != m_pictures.end())
        {
            picture = known->second;

            if (picture == user.next || (user.next == nullptr && user.animation == nullptr && picture == user.shown))
            {
                return;
            }
        }
        else
        {
            picture->brush = m_compositor.CreateSurfaceBrush();
            picture->brush.Stretch(CompositionStretch::Fill);

            if (picture->kind == Kind::Outline)
            {
                picture->background = picture->brush;

                m_newPictures.push_back(picture);
                Invalidate();
            }
            else
            {
                auto mask = m_compositor.CreateMaskBrush();
                mask.Mask(GetMask(*picture)->brush);

                if (picture->kind == Kind::Text)
                {
                    auto gradient = m_compositor.CreateLinearGradientBrush();
                    gradient.StartPoint({ 0, 0 });
                    gradient.EndPoint({ 0, 1 });
                    gradient.ColorStops().Append(m_compositor.CreateColorGradientStop(0, picture->top));
                    gradient.ColorStops().Append(m_compositor.CreateColorGradientStop(1, picture->bottom));
                    mask.Source(gradient);

                    m_newPictures.push_back(picture);
                    Invalidate();
                }
                else
                {
                    mask.Source(picture->brush);
                    picture->loading = true;

                    {
                        std::lock_guard const guard(m_lock);
                        m_loading.push_back(picture);
                    }

                    SubmitThreadpoolWork(m_work);
                }

                picture->background = mask;
            }

            m_pictures.emplace(picture->key, picture);
        }

        picture->users++;

        if (picture->drawn)
        {
            Forget(user.next);
            Show(user, picture);
            return;
        }

        if (user.next == nullptr)
        {
            m_waiting.push_back(id);
        }
        else
        {
            Forget(user.next);
        }

        user.next = picture;
    }

    // The visual has the picture's reference already, as its next.
    void PictureLoader::Show(User& user, std::shared_ptr<Picture> const& picture)
    {
        Forget(user.shown);
        Stop(user);

        user.shown = picture;
        user.visual.Brush(picture->background);

        if (picture->kind == Kind::Text)
        {
            if (user.text == nullptr)
            {
                user.text = m_compositor.CreateSpriteVisual();
                user.text.RelativeSizeAdjustment({ 1, 1 });
                user.visual.Children().InsertAtTop(user.text);
            }

            user.text.Brush(picture->brush);
            user.text.IsVisible(true);
        }
        else if (user.text)
        {
            user.text.IsVisible(false);
            user.text.Brush(nullptr);
        }
    }

    void PictureLoader::SetSticker(uint64_t id, hstring const& filePath, Telegram::Native::PictureFormat format, int32_t size, int32_t plays)
    {
        auto const side = static_cast<int32_t>(std::lround(size * m_scale));
        plays = std::max(plays, 0);

        Play(id, std::wstring(filePath) + L"|" + std::to_wstring(side) + L"|" + std::to_wstring(plays), side, [&](Animation& animation)
        {
            animation.path = filePath;
            animation.format = format;
            animation.plays = plays;
        });
    }

    void PictureLoader::SetParticles(uint64_t id, Windows::UI::Color color, int32_t size)
    {
        auto const side = static_cast<int32_t>(std::lround(size * m_scale));

        Play(id, L"particles|" + std::to_wstring(ToKey(color)) + L"|" + std::to_wstring(side), side, [&](Animation& animation)
        {
            animation.color = color;
        });
    }

    template<typename T>
    void PictureLoader::Play(uint64_t id, std::wstring const& key, int32_t side, T&& describe)
    {
        auto found = m_users.find(id);
        if (found == m_users.end() || m_closed || side <= 0)
        {
            return;
        }

        auto& user = found->second;

        if (user.animation && user.animation->key == key)
        {
            return;
        }

        std::shared_ptr<Animation> animation;

        {
            std::lock_guard const guard(m_lock);
            if (auto known = m_animations.find(key); known != m_animations.end())
            {
                animation = known->second;
            }
        }

        if (animation == nullptr)
        {
            auto surface = m_owner->CreateFrameSurface(m_device, side, side, 0);
            if (surface == nullptr)
            {
                return;
            }

            animation = std::make_shared<Animation>();
            animation->key = key;
            animation->side = side;
            describe(*animation);
            animation->surface.copy_from(winrt::get_self<FrameSurface>(surface));
            animation->brush = CreateBrush(surface.Surface());

            {
                std::lock_guard const guard(m_lock);
                m_animations.emplace(key, animation);
            }

            if (!m_thread.joinable())
            {
                m_thread = std::thread(&PictureLoader::RunSafely, this);
            }

            SetEvent(m_signal.get());
        }

        animation->users++;

        Forget(user.next);
        Stop(user);
        user.animation = animation;

        if (user.playable && animation->playing++ == 0)
        {
            SetEvent(m_signal.get());
        }

        if (animation->drawn)
        {
            ShowAnimation(user);
        }
        else if (std::find(m_starting.begin(), m_starting.end(), id) == m_starting.end())
        {
            m_starting.push_back(id);
        }
    }

    // What the visual showed stays until the animation has a frame, as an outline does until the first one.
    void PictureLoader::ShowAnimation(User& user)
    {
        Forget(user.shown);

        if (user.text)
        {
            user.text.IsVisible(false);
            user.text.Brush(nullptr);
        }

        Paint(user);
    }

    void PictureLoader::SetColor(uint64_t id, Windows::UI::Color color)
    {
        if (auto found = m_users.find(id); found != m_users.end())
        {
            found->second.color = color;
            Paint(found->second);
        }
    }

    void PictureLoader::SetPlayable(uint64_t id, bool playable)
    {
        auto found = m_users.find(id);
        if (found == m_users.end() || found->second.playable == playable)
        {
            return;
        }

        auto& user = found->second;
        user.playable = playable;

        if (user.animation == nullptr)
        {
            return;
        }

        if (!playable)
        {
            user.animation->playing--;
        }
        else if (user.animation->playing++ == 0)
        {
            SetEvent(m_signal.get());
        }
    }

    void PictureLoader::IsPaused(bool value)
    {
        if (m_paused.exchange(value) && !value)
        {
            SetEvent(m_signal.get());
        }
    }

    void PictureLoader::Stop(User& user)
    {
        if (user.playable && user.animation)
        {
            user.animation->playing--;
        }

        Forget(user.animation);
    }

    // The clock thread's, and its idle check's, which reads it on any turn.
    bool PictureLoader::Due(Animation const& animation) const noexcept
    {
        if (animation.done)
        {
            return false;
        }
        else if (!animation.framed || (animation.plays == 1 && animation.running))
        {
            return true;
        }

        return animation.playing > 0 && (animation.plays == 1 || !m_paused);
    }

    // A color is a brush over the surface the animation shares, so a new one draws nothing again.
    void PictureLoader::Paint(User& user)
    {
        if (user.animation == nullptr || !user.animation->drawn)
        {
            return;
        }

        if (user.color.A == 0)
        {
            user.visual.Brush(user.animation->brush);
            return;
        }

        if (user.tinted == nullptr)
        {
            user.tint = m_compositor.CreateColorBrush();
            user.tinted = m_compositor.CreateMaskBrush();
            user.tinted.Source(user.tint);
        }

        user.tint.Color(user.color);
        user.tinted.Mask(user.animation->brush);
        user.visual.Brush(user.tinted);
    }

    void PictureLoader::Clear(uint64_t id)
    {
        if (auto found = m_users.find(id); found != m_users.end())
        {
            Forget(found->second);
            found->second.visual.Brush(nullptr);
        }
    }

    void PictureLoader::Remove(uint64_t id)
    {
        if (auto found = m_users.find(id); found != m_users.end())
        {
            Forget(found->second);
            m_users.erase(found);
        }
    }

    void PictureLoader::Forget(User& user)
    {
        Forget(user.shown);
        Forget(user.next);
        Stop(user);

        if (user.text)
        {
            user.text.IsVisible(false);
            user.text.Brush(nullptr);
        }
    }

    void PictureLoader::Forget(std::shared_ptr<Picture>& picture)
    {
        if (picture && --picture->users == 0)
        {
            m_pictures.erase(picture->key);
            picture->closed = true;

            if (picture->surface)
            {
                picture->surface.Close();
            }
        }

        picture = nullptr;
    }

    void PictureLoader::Forget(std::shared_ptr<Animation>& animation)
    {
        if (animation && --animation->users == 0)
        {
            {
                std::lock_guard const guard(m_lock);
                m_animations.erase(animation->key);
            }

            animation->closed = true;
            animation->surface->Close();
        }

        animation = nullptr;
    }

    CompositionDrawingSurface PictureLoader::CreateSurface(int32_t side)
    {
        return m_device.CreateDrawingSurface2({ side, side }, DirectXPixelFormat::B8G8R8A8UIntNormalized, DirectXAlphaMode::Premultiplied);
    }

    CompositionSurfaceBrush PictureLoader::CreateBrush(CompositionDrawingSurface const& surface)
    {
        auto brush = m_compositor.CreateSurfaceBrush(surface);
        brush.Stretch(CompositionStretch::Fill);
        return brush;
    }

    // The shape is a mask rather than a clip: the compositor cuts uneven corners at some radii.
    std::shared_ptr<PictureLoader::Mask> const& PictureLoader::GetMask(Picture const& picture)
    {
        auto const side = static_cast<int32_t>(std::lround(picture.size * picture.scale));
        auto const radius = static_cast<float>(picture.radius * picture.scale);

        // Within a hundredth of a pixel is the same mask.
        auto& mask = m_masks[{ static_cast<int32_t>(picture.shape), static_cast<int32_t>(std::lround(radius * 100)), side }];
        if (mask == nullptr)
        {
            mask = std::make_shared<Mask>();
            mask->shape = picture.shape;
            mask->radius = radius;
            mask->side = side;
            mask->brush = m_compositor.CreateSurfaceBrush();
            mask->brush.Stretch(CompositionStretch::Fill);

            m_newMasks.push_back(mask);
            Invalidate();
        }

        return mask;
    }

#pragma endregion

#pragma region Clock

    // An exception, which here means that memory has run out, would end the app if it left the thread.
    void PictureLoader::RunSafely() noexcept
    {
        while (!m_closed)
        {
            try
            {
                Run();
            }
            catch (...)
            {
                // The next tick tries again.
            }
        }
    }

    // Keeps time and nothing else: on each tick it hands the animations whose next frame is due to
    // the pool. 60 a second at most, whatever the display's rate.
    void PictureLoader::Run()
    {
        auto const interval = Frequency() / 60;
        int64_t next = 0;

        while (!m_closed)
        {
            bool idle = true;

            {
                std::lock_guard const guard(m_lock);

                for (auto const& [key, animation] : m_animations)
                {
                    if (Due(*animation))
                    {
                        idle = false;
                        break;
                    }
                }
            }

            if (idle)
            {
                WaitForSingleObject(m_signal.get(), INFINITE);
                continue;
            }

            m_owner->WaitForCompositorClock();

            auto const time = Now();

            // A quarter of a tick early still counts, or a 60 Hz clock that drifts a hair from this
            // one would miss.
            if (time + interval / 4 < next)
            {
                continue;
            }

            next = time - next > interval
                ? time + interval
                : next + interval;

            size_t items = 0;
            bool post = false;

            {
                std::lock_guard const guard(m_lock);
                size_t due = 0;
                size_t shown = 0;

                for (auto const& [key, animation] : m_animations)
                {
                    if (animation->turn != Turn::Clock || !Due(*animation))
                    {
                        continue;
                    }

                    if (animation->plays == 1 && animation->framed)
                    {
                        animation->running = true;
                    }

                    switch (Advance(*animation, time))
                    {
                    case Step::Decode:
                        m_due.push_back(animation);
                        m_decoding++;
                        animation->turn = Turn::Pool;
                        due++;
                        break;
                    case Step::Show:
                        m_decoded.push_back(animation);
                        animation->turn = Turn::Drawing;
                        shown++;
                        break;
                    default:
                        break;
                    }
                }

                items = (m_due.size() + c_batch - 1) / c_batch;
                m_passes += due > 0 ? 1 : 0;

                // While anything decodes, the last decode posts, and these are drawn in its frame.
                post = shown > 0 && m_decoding == 0;
            }

            for (size_t i = 0; i < items; i++)
            {
                SubmitThreadpoolWork(m_work);
            }

            if (post)
            {
                Post();
            }
        }
    }

    // Whether a frame is due, which for a Lottie it leaves in target.
    PictureLoader::Step PictureLoader::Advance(Animation& animation, int64_t time)
    {
        // Total is 0 until it has been loaded, and negative once it could not be.
        if (animation.total == 0)
        {
            return Step::Decode;
        }
        else if (animation.total < 0)
        {
            return Step::Wait;
        }

        // Held while its cache is being built: rendering a cold screenful live is the cost the
        // cache exists to avoid, and a video's build walks the decoder a frame would come from.
        if (animation.source && winrt::get_self<LottieAnimation>(animation.source)->IsCaching())
        {
            return Step::Wait;
        }
        else if (animation.video && animation.video.IsCaching())
        {
            return Step::Wait;
        }

        if (animation.last != 0)
        {
            auto const elapsed = (time - animation.last) / static_cast<double>(Frequency());

            // After a gap of more than four ticks it goes on from the frame that was next, so a
            // stall plays as a pause and not as a jump.
            if (elapsed > 4.0 / 60)
            {
                animation.clock = animation.video
                    ? animation.pending ? animation.pendingDue : animation.lastPosition + animation.frameDuration
                    : animation.next / animation.rate;
            }
            else
            {
                animation.clock += elapsed;
            }
        }

        animation.last = time;

        if (animation.video)
        {
            return AdvanceVideo(animation);
        }

        // The nearest frame, not the last one to have started, which would repeat one and skip the
        // next with every millisecond of jitter when both run at the display's rate.
        auto const due = static_cast<int32_t>(std::floor(animation.clock * animation.rate + 0.5));
        if (due < animation.next)
        {
            return Step::Wait;
        }

        // Behind, the frames in between are passed over, but never the last one, which ends a play.
        animation.target = std::clamp(due, 0, animation.total - 1);
        animation.next = animation.target + 1;

        if (animation.next >= animation.total)
        {
            if (animation.plays > 0 && ++animation.loops >= animation.plays)
            {
                animation.done = true;
                return Step::Decode;
            }

            animation.next = 0;
            animation.clock -= animation.total / animation.rate;
        }

        return Step::Decode;
    }

    // A decoded frame waits for its own time, and the next one is decoded once it has been shown.
    PictureLoader::Step PictureLoader::AdvanceVideo(Animation& animation)
    {
        if (!animation.pending)
        {
            return Step::Decode;
        }

        // Half a frame early counts: a time that falls on a vblank is otherwise met or missed by jitter.
        if (animation.clock + 0.5 / animation.rate < animation.pendingDue)
        {
            return Step::Wait;
        }

        return Present(animation);
    }

    PictureLoader::Step PictureLoader::Present(Animation& animation)
    {
        animation.pending = false;
        animation.lastPosition = animation.pendingSeconds;
        animation.index++;
        animation.framed = true;

        // The file says when a play ends, on its last frame. A video whose first frame is its last
        // is a still.
        if (animation.pendingCompleted && animation.index == 1)
        {
            animation.done = true;
        }
        else if (animation.pendingCompleted)
        {
            animation.index = 0;
            animation.loopEnded = !animation.pendingWrapped;

            if (animation.plays > 0 && ++animation.loops >= animation.plays)
            {
                animation.done = true;
            }
        }

        return Step::Show;
    }

#pragma endregion

#pragma region Pool

    void CALLBACK PictureLoader::OnWork(PTP_CALLBACK_INSTANCE, void* context, PTP_WORK)
    {
        try
        {
            static_cast<PictureLoader*>(context)->Work();
        }
        catch (...)
        {
            // Memory has run out.
        }
    }

    // An item takes what it finds, a photo first, whatever it was submitted for.
    void PictureLoader::Work()
    {
        std::shared_ptr<Picture> picture;
        std::shared_ptr<Animation> batch[c_batch];
        size_t count = 0;

        {
            std::lock_guard const guard(m_lock);

            if (!m_loading.empty())
            {
                picture = std::move(m_loading.front());
                m_loading.pop_front();
            }
            else
            {
                while (count < c_batch && !m_due.empty())
                {
                    batch[count++] = std::move(m_due.front());
                    m_due.pop_front();
                }
            }
        }

        if (picture)
        {
            if (!picture->closed)
            {
                try
                {
                    Load(*picture);
                }
                catch (...)
                {
                    picture->pixels = {};
                }
            }

            {
                std::lock_guard const guard(m_lock);
                m_loaded.push_back(std::move(picture));
            }

            Post();
            return;
        }

        for (size_t i = 0; i < count; i++)
        {
            if (!batch[i]->closed)
            {
                try
                {
                    Decode(*batch[i]);
                }
                catch (...)
                {
                    Fail(*batch[i]);
                }
            }
        }

        bool last;

        {
            std::lock_guard const guard(m_lock);
            m_decoding -= count;

            for (size_t i = 0; i < count; i++)
            {
                m_decoded.push_back(std::move(batch[i]));
            }

            last = m_decoding == 0 && !m_decoded.empty();
        }

        // One post for a tick's animations, so that they are drawn in one frame.
        if (last)
        {
            Post();
        }
    }

    void PictureLoader::Decode(Animation& animation)
    {
        if (animation.color.A != 0)
        {
            DecodeParticles(animation);
            return;
        }

        switch (animation.format)
        {
        case Telegram::Native::PictureFormat::Video:
            DecodeVideo(animation);
            break;
        case Telegram::Native::PictureFormat::WebP:
            DecodeWebP(animation);
            break;
        default:
            DecodeLottie(animation);
            break;
        }
    }

    void PictureLoader::DecodeLottie(Animation& animation)
    {
        if (animation.source == nullptr)
        {
            animation.source = LottieAnimation::LoadFromFile(animation.path, animation.side, animation.side, true, nullptr);

            if (animation.source == nullptr)
            {
                Fail(animation);
                return;
            }

            auto const source = winrt::get_self<LottieAnimation>(animation.source);
            animation.rate = source->FrameRate() > 0 ? source->FrameRate() : 60;
            animation.total = std::max(source->TotalFrame(), 1);
            animation.target = 0;
            animation.next = animation.total > 1 ? 1 : 0;
            animation.done = animation.total == 1;
            animation.frame = BufferSurface::Create(static_cast<uint32_t>(animation.side * animation.side * 4));
        }

        winrt::get_self<LottieAnimation>(animation.source)->RenderSync(animation.frame, animation.target);

        animation.framed = true;
        animation.ready = Now();
        animation.turn = Turn::Drawing;
    }

    void PictureLoader::DecodeVideo(Animation& animation)
    {
        auto const side = animation.side;

        if (animation.video == nullptr)
        {
            animation.video = CachedVideoAnimation::LoadFromFile(winrt::make<FileVideoSource>(animation.path), side, side, true, true, false);

            if (animation.video == nullptr)
            {
                Fail(animation);
                return;
            }

            animation.width = animation.video.PixelWidth();
            animation.height = animation.video.PixelHeight();

            if (animation.width <= 0 || animation.height <= 0)
            {
                Fail(animation);
                return;
            }

            animation.rate = std::clamp(animation.video.FrameRate(), 1.0, 60.0);
            animation.total = 1;
            animation.frame = BufferSurface::Create(static_cast<uint32_t>(side * side * 4));
            animation.decoded = animation.width == side && animation.height == side
                ? animation.frame
                : BufferSurface::Create(static_cast<uint32_t>(animation.width * animation.height * 4));

            // One frame behind zero, so the first decode is not taken for one that fell behind.
            animation.frameDuration = 1 / animation.rate;
            animation.lastPosition = -animation.frameDuration;
            animation.clock = 0;

            if (animation.video.IsCaching())
            {
                animation.turn = Turn::Clock;
                return;
            }
        }

        // As though the play's last frame had been held for its length, with what the clock ran
        // past that carried into the next one.
        auto previous = animation.lastPosition;
        auto const nextLoop = [&]
        {
            animation.clock -= previous + animation.frameDuration;
            previous = -animation.frameDuration;
        };

        if (animation.loopEnded)
        {
            animation.loopEnded = false;
            nextLoop();
        }

        // Within a frame and a half of the clock the next frame is on time. Further behind, the
        // frames before the clock are passed over rather than every one of them shown late.
        auto const behind = animation.clock - (previous + animation.frameDuration) > animation.frameDuration * 1.5;

        double seconds = 0;
        bool completed = false;

        if (!animation.video.RenderSync(animation.decoded, behind ? animation.clock - animation.frameDuration : 0, seconds, completed))
        {
            // Without completed the decoder is still in a trimmed file's lead-in, and the clock
            // waits on the frame that is next.
            if (completed)
            {
                animation.done = true;
            }
            else
            {
                animation.lastPosition = previous;
                animation.clock = previous + animation.frameDuration;
            }

            animation.turn = Turn::Clock;
            return;
        }

        // Decoding live seeks back and goes on in the same call, so it reports the end of a play on
        // the next one's first frame: the time going back tells it apart from the cache's report
        // on the last frame.
        auto const wrapped = completed && seconds < previous;
        if (wrapped)
        {
            nextLoop();
        }

        // A gap that spans frames passed over is not a frame's length, so it is only measured on
        // time. A time that did not move forward is a frame shown at once.
        if (seconds > previous)
        {
            if (!behind)
            {
                animation.frameDuration = seconds - previous;
            }

            animation.pendingDue = seconds;
        }
        else
        {
            animation.pendingDue = animation.clock;
        }

        if (animation.decoded != animation.frame)
        {
            if (animation.width > side || animation.height > side)
            {
                Shrink(animation.decoded, animation.width, animation.height, animation.frame, side);
            }
            else
            {
                Place(animation.decoded, animation.width, animation.height, animation.frame, side);
            }
        }

        animation.pending = true;
        animation.pendingSeconds = seconds;
        animation.pendingCompleted = completed;
        animation.pendingWrapped = wrapped;
        animation.ready = Now();
        animation.turn = AdvanceVideo(animation) == Step::Show ? Turn::Drawing : Turn::Clock;
    }

    // Each frame moves the particles on by a 30th of a second, so they are drawn at that rate.
    void PictureLoader::DecodeParticles(Animation& animation)
    {
        if (animation.particles == nullptr)
        {
            animation.particles = winrt::make<ParticlesAnimation>(animation.side, animation.side, m_scale, Telegram::Native::ParticlesType::Status, animation.color, Windows::UI::Color{});
            animation.frame = BufferSurface::Create(static_cast<uint32_t>(animation.side * animation.side * 4));
            animation.rate = 30;
            animation.total = std::numeric_limits<int32_t>::max();
            animation.next = 1;
        }

        animation.particles.RenderSync(animation.frame);

        animation.framed = true;
        animation.ready = Now();
        animation.turn = Turn::Drawing;
    }

    void PictureLoader::DecodeWebP(Animation& animation)
    {
        int32_t width = 0;
        int32_t height = 0;

        auto pixels = Direct2DDevice::DrawWebP(animation.path, animation.side, width, height);
        if (pixels == nullptr || width <= 0 || height <= 0 || pixels.Length() < static_cast<uint32_t>(width * height * 4))
        {
            Fail(animation);
            return;
        }

        animation.frame = BufferSurface::Create(static_cast<uint32_t>(animation.side * animation.side * 4));
        Place(pixels, width, height, animation.frame, animation.side);

        animation.total = 1;
        animation.done = true;
        animation.framed = true;
        animation.ready = Now();
        animation.turn = Turn::Drawing;
    }

    // Shown as nothing, and not tried again while it is in use.
    void PictureLoader::Fail(Animation& animation)
    {
        animation.total = -1;
        animation.done = true;
        animation.turn = Turn::Clock;
    }

    void PictureLoader::Load(Picture& picture)
    {
        auto const& factory = m_owner->m_wicFactory;

        winrt::com_ptr<IWICBitmapDecoder> decoder;
        winrt::com_ptr<IWICBitmapFrameDecode> frame;
        UINT width = 0;
        UINT height = 0;

        if (picture.kind == Kind::Thumbnail)
        {
            winrt::com_ptr<IWICStream> stream;

            if (FAILED(factory->CreateStream(stream.put()))
                || FAILED(stream->InitializeFromMemory(picture.data.data(), static_cast<DWORD>(picture.data.size())))
                || FAILED(factory->CreateDecoderFromStream(stream.get(), nullptr, WICDecodeMetadataCacheOnDemand, decoder.put())))
            {
                return;
            }
        }
        else if (FAILED(factory->CreateDecoderFromFilename(picture.path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, decoder.put())))
        {
            return;
        }

        if (FAILED(decoder->GetFrame(0, frame.put()))
            || FAILED(frame->GetSize(&width, &height))
            || width == 0 || height == 0)
        {
            return;
        }

        // A thumbnail is drawn at its own size and stretched, as XAML does.
        if (picture.kind == Kind::Thumbnail)
        {
            picture.side = static_cast<int32_t>(std::min(width, height));
        }

        // Fills the square, as UniformToFill does, and the middle is what is kept.
        auto const side = static_cast<UINT>(picture.side);
        auto const ratio = std::max(side / static_cast<double>(width), side / static_cast<double>(height));
        auto const scaledWidth = std::max(side, static_cast<UINT>(std::lround(width * ratio)));
        auto const scaledHeight = std::max(side, static_cast<UINT>(std::lround(height * ratio)));

        winrt::com_ptr<IWICFormatConverter> converter;
        winrt::com_ptr<IWICBitmapScaler> scaler;

        if (FAILED(factory->CreateFormatConverter(converter.put()))
            || FAILED(converter->Initialize(frame.get(), GUID_WICPixelFormat32bppPBGRA, WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom))
            || FAILED(factory->CreateBitmapScaler(scaler.put()))
            || FAILED(scaler->Initialize(converter.get(), scaledWidth, scaledHeight, WICBitmapInterpolationModeFant)))
        {
            return;
        }

        WICRect const area{ static_cast<INT>((scaledWidth - side) / 2), static_cast<INT>((scaledHeight - side) / 2), static_cast<INT>(side), static_cast<INT>(side) };
        picture.pixels.resize(static_cast<size_t>(side) * side * 4);

        if (FAILED(scaler->CopyPixels(&area, side * 4, static_cast<UINT>(picture.pixels.size()), picture.pixels.data())))
        {
            picture.pixels.clear();
        }
        else if (picture.kind == Kind::Thumbnail)
        {
            GaussianBlur::Apply(picture.pixels.data(), side, side, c_thumbnailBlur);
        }
    }

#pragma endregion

#pragma region Drawing

    // At most one is waiting, so a UI thread that has been stuck finds one item and not a backlog.
    void PictureLoader::Post()
    {
        if (m_closed || m_posted.exchange(true))
        {
            return;
        }

        try
        {
            if (m_queue.TryEnqueue([weak = get_weak()]
            {
                if (auto strong = weak.get())
                {
                    strong->Invalidate();
                }
            }))
            {
                return;
            }
        }
        catch (...)
        {
            // The thread is going away with its window.
        }

        m_posted = false;
    }

    void PictureLoader::Invalidate()
    {
        if (m_closed)
        {
            return;
        }

        if (m_callback)
        {
            try
            {
                RenderCallback::Invalidate(m_element);
            }
            catch (...)
            {
                m_posted = false;
            }

            return;
        }

        if (m_rendering.exchange(true))
        {
            return;
        }

        try
        {
            if (m_queue.TryEnqueue([weak = get_weak()]
            {
                if (auto strong = weak.get())
                {
                    strong->m_rendering = false;
                    strong->OnRender();
                }
            }))
            {
                return;
            }
        }
        catch (...)
        {
            // The thread is going away with its window.
        }

        m_rendering = false;
    }

    // Posted rather than drawn here: nothing says which thread raises the event.
    void PictureLoader::OnRenderingDeviceReplaced(CompositionGraphicsDevice const&, RenderingDeviceReplacedEventArgs const&)
    {
        if (m_closed)
        {
            return;
        }

        try
        {
            m_queue.TryEnqueue([weak = get_weak()]
            {
                if (auto strong = weak.get())
                {
                    strong->Redraw();
                }
            });
        }
        catch (...)
        {
            // The thread is going away with its window.
        }
    }

    // The surfaces are still there, empty. What is in them is shown meanwhile, so it is drawn again
    // without anything waiting for it.
    void PictureLoader::Redraw()
    {
        if (m_closed)
        {
            return;
        }

        for (auto const& [key, mask] : m_masks)
        {
            m_newMasks.push_back(mask);
        }

        size_t loads = 0;

        for (auto const& [key, picture] : m_pictures)
        {
            if (picture->kind == Kind::Text || picture->kind == Kind::Outline)
            {
                m_newPictures.push_back(picture);
            }
            else if (!picture->loading)
            {
                picture->loading = true;

                std::lock_guard const guard(m_lock);
                m_loading.push_back(picture);
                loads++;
            }
        }

        {
            std::lock_guard const guard(m_lock);

            // The last frame is still in the buffer, and no other would come for a still, or for
            // what has ended or is paused. On any other turn the pool or the drawing still has it.
            for (auto const& [key, animation] : m_animations)
            {
                if (animation->turn == Turn::Clock && animation->framed && animation->frame)
                {
                    m_decoded.push_back(animation);
                    animation->ready = Now();
                    animation->turn = Turn::Drawing;
                }
            }
        }

        for (size_t i = 0; i < loads; i++)
        {
            SubmitThreadpoolWork(m_work);
        }

        Invalidate();
    }

    // XAML's frame: what is drawn here goes out with it, and nothing here may change the tree.
    void PictureLoader::OnRender()
    {
        if (m_closed)
        {
            return;
        }

        auto const started = Now();
        m_posted = false;

        {
            std::lock_guard const guard(m_lock);
            m_drawing.swap(m_decoded);
            m_drawingPictures.swap(m_loaded);
        }

        for (auto const& mask : m_newMasks)
        {
            m_stats.Failures += Draw(*mask) ? 0 : 1;
        }

        for (auto const& picture : m_newPictures)
        {
            m_stats.Failures += (picture->closed || Draw(*picture)) ? 0 : 1;
        }

        for (auto const& picture : m_drawingPictures)
        {
            picture->loading = false;
            m_stats.Failures += (picture->closed || Draw(*picture)) ? 0 : 1;
        }

        for (auto const& animation : m_drawing)
        {
            if (animation->closed || animation->turn != Turn::Drawing)
            {
                continue;
            }

            if (animation->surface->Draw(animation->frame))
            {
                animation->drawn = true;
                m_stats.Frames++;
                m_stats.Late += started - animation->ready > Frequency() / 60 ? 1 : 0;
            }
            else
            {
                m_stats.Failures++;
            }

            animation->turn = Turn::Clock;
        }

        // One that failed waits on, showing what it showed before, until something else is set.
        if (!m_newPictures.empty() || !m_drawingPictures.empty())
        {
            size_t kept = 0;

            for (auto const id : m_waiting)
            {
                auto found = m_users.find(id);
                if (found == m_users.end() || found->second.next == nullptr)
                {
                    continue;
                }

                auto& user = found->second;
                if (user.next->drawn)
                {
                    auto next = std::move(user.next);
                    Show(user, next);
                }
                else
                {
                    m_waiting[kept++] = id;
                }
            }

            m_waiting.resize(kept);
        }

        if (!m_starting.empty() && !m_drawing.empty())
        {
            size_t kept = 0;

            for (auto const id : m_starting)
            {
                auto found = m_users.find(id);
                if (found == m_users.end() || found->second.animation == nullptr)
                {
                    continue;
                }

                if (found->second.animation->drawn)
                {
                    ShowAnimation(found->second);
                }
                else
                {
                    m_starting[kept++] = id;
                }
            }

            m_starting.resize(kept);
        }

        m_newMasks.clear();
        m_newPictures.clear();
        m_drawingPictures.clear();
        m_drawing.clear();

        auto const elapsed = (Now() - started) * 1000.0 / Frequency();
        m_stats.DrawTime += elapsed;
        m_stats.LongestDraw = std::max(m_stats.LongestDraw, elapsed);
    }

    template<typename T>
    bool PictureLoader::DrawInto(CompositionDrawingSurface const& surface, T&& draw)
    {
        auto const interop = surface.try_as<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop>();
        if (interop == nullptr)
        {
            return false;
        }

        winrt::com_ptr<ID2D1DeviceContext> context;
        POINT offset;

        if (FAILED(interop->BeginDraw(nullptr, __uuidof(ID2D1DeviceContext), context.put_void(), &offset)))
        {
            return false;
        }

        context->SetTransform(D2D1::Matrix3x2F::Translation(static_cast<float>(offset.x), static_cast<float>(offset.y)));
        context->Clear(D2D1::ColorF(0, 0, 0, 0));
        context->SetAntialiasMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);

        // Whatever this returns, EndDraw has to follow: a device takes one session at a time.
        HRESULT const result = draw(context.get(), offset);

        return SUCCEEDED(interop->EndDraw()) && SUCCEEDED(result);
    }

    bool PictureLoader::Draw(Mask& mask)
    {
        try
        {
            if (mask.surface == nullptr)
            {
                mask.surface = CreateSurface(mask.side);
                mask.brush.Surface(mask.surface);
            }
        }
        catch (...)
        {
            // Throws while the rendering device is lost.
            return false;
        }

        return DrawInto(mask.surface, [&](ID2D1DeviceContext* context, POINT) -> HRESULT
        {
            winrt::com_ptr<ID2D1SolidColorBrush> brush;
            auto const shape = m_owner->CreatePictureShape(mask.shape, mask.radius, static_cast<float>(mask.side));
            auto const result = context->CreateSolidColorBrush(D2D1::ColorF(1, 1, 1, 1), brush.put());

            if (shape == nullptr || FAILED(result))
            {
                return E_FAIL;
            }

            context->FillGeometry(shape.get(), brush.get());
            return S_OK;
        });
    }

    bool PictureLoader::Draw(Picture& picture)
    {
        auto const text = picture.kind == Kind::Text;
        auto const outline = picture.kind == Kind::Outline;
        if ((!text && !outline && picture.pixels.empty()) || picture.side <= 0)
        {
            return false;
        }

        try
        {
            if (picture.surface == nullptr)
            {
                picture.surface = CreateSurface(picture.side);
                picture.brush.Surface(picture.surface);
            }
        }
        catch (...)
        {
            return false;
        }

        auto const drawn = DrawInto(picture.surface, [&](ID2D1DeviceContext* context, POINT offset) -> HRESULT
        {
            if (text)
            {
                auto const scale = static_cast<float>(picture.scale);
                context->SetTransform(D2D1::Matrix3x2F::Scale(scale, scale)
                    * D2D1::Matrix3x2F::Translation(static_cast<float>(offset.x), static_cast<float>(offset.y)));

                return DrawInitials(context, picture);
            }
            else if (outline)
            {
                return DrawOutline(context, picture);
            }

            winrt::com_ptr<ID2D1Bitmap1> bitmap;
            D2D1_BITMAP_PROPERTIES1 const properties{ { DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED }, 96, 96, D2D1_BITMAP_OPTIONS_NONE, nullptr };
            auto const result = context->CreateBitmap(D2D1::SizeU(picture.side, picture.side), picture.pixels.data(), picture.side * 4, properties, bitmap.put());

            if (SUCCEEDED(result))
            {
                context->DrawBitmap(bitmap.get());
            }

            return result;
        });

        picture.pixels = {};
        picture.drawn = picture.drawn || drawn;
        return drawn;
    }

    // The sticker's box fitted to the square and centred, filled in the placeholder's grey.
    HRESULT PictureLoader::DrawOutline(ID2D1DeviceContext* context, Picture const& picture)
    {
        winrt::com_ptr<ID2D1DeviceContext5> svg;
        if (FAILED(context->QueryInterface(IID_PPV_ARGS(svg.put()))))
        {
            return E_NOINTERFACE;
        }

        auto const document = L"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 " + std::to_wstring(picture.width) + L" " + std::to_wstring(picture.height)
            + L"\"><path fill=\"#7A8A96\" fill-opacity=\"0.2\" d=\"" + std::wstring(picture.text) + L"\"/></svg>";

        winrt::com_ptr<IStream> stream;
        HRESULT result = CreateStreamOnHGlobal(nullptr, TRUE, stream.put());
        if (FAILED(result))
        {
            return result;
        }

        auto const bytes = winrt::to_string(document);
        if (FAILED(result = stream->Write(bytes.data(), static_cast<ULONG>(bytes.size()), nullptr))
            || FAILED(result = stream->Seek({}, STREAM_SEEK_SET, nullptr)))
        {
            return result;
        }

        winrt::com_ptr<ID2D1SvgDocument> parsed;
        auto const side = static_cast<float>(picture.side);

        if (FAILED(result = svg->CreateSvgDocument(stream.get(), D2D1::SizeF(side, side), parsed.put())))
        {
            return result;
        }

        svg->DrawSvgDocument(parsed.get());
        return S_OK;
    }

    // As the control's TextBlock: centred in what its margin leaves, on whole pixels.
    HRESULT PictureLoader::DrawInitials(ID2D1DeviceContext* context, Picture const& picture)
    {
        auto const& factory = m_owner->m_dwriteFactory;
        auto const size = static_cast<float>(picture.size);
        auto const* resolved = m_owner->m_fontChains ? m_owner->m_fontChains->Resolve(picture.family) : nullptr;

        winrt::com_ptr<IDWriteTextFormat> format;
        HRESULT result = factory->CreateTextFormat(
            resolved ? resolved->Family.c_str() : L"Segoe UI",
            resolved ? resolved->Collection.get() : nullptr,
            static_cast<DWRITE_FONT_WEIGHT>(picture.weight),
            DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
            picture.fontSize, L"", format.put());

        if (FAILED(result))
        {
            return result;
        }

        format->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);

        winrt::com_ptr<IDWriteTextLayout> layout;
        winrt::com_ptr<ID2D1SolidColorBrush> brush;
        DWRITE_TEXT_METRICS metrics{};

        if (FAILED(result = factory->CreateTextLayout(picture.text.c_str(), picture.text.size(), format.get(), size, size, layout.put())))
        {
            return result;
        }

        if (resolved && resolved->Fallback)
        {
            if (auto const fallback = layout.try_as<IDWriteTextLayout2>())
            {
                fallback->SetFontFallback(resolved->Fallback.get());
            }
        }

        DWRITE_LINE_METRICS line{};
        UINT32 lines = 0;

        if (FAILED(result = layout->GetMetrics(&metrics))
            || FAILED(result = layout->GetLineMetrics(&line, 1, &lines))
            || FAILED(result = context->CreateSolidColorBrush(D2D1::ColorF(1, 1, 1, 1), brush.put())))
        {
            return result;
        }

        auto const scale = static_cast<float>(picture.scale);
        auto const snap = [scale](float value) { return std::round(value * scale) / scale; };

        // XAML sizes the line by the first family's regular face, whichever font draws the
        // letters: a line gap's height below the baseline and its ascent above it.
        auto height = line.height;
        auto ascent = line.baseline;

        if (auto const* face = resolved ? GetLineMetrics(*resolved) : nullptr)
        {
            auto const em = picture.fontSize / face->designUnitsPerEm;
            height = (face->ascent + face->descent + face->lineGap) * em;
            ascent = face->ascent * em;
        }

        auto const x = snap((size - metrics.widthIncludingTrailingWhitespace) / 2);
        auto const y = snap(picture.marginTop + (size - picture.marginTop - picture.marginBottom - height) / 2) + ascent - line.baseline;

        context->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        context->DrawTextLayout(D2D1::Point2F(x, y), layout.get(), brush.get(), D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT);

        return S_OK;
    }

    DWRITE_FONT_METRICS const* PictureLoader::GetLineMetrics(ResolvedFontFamily const& resolved)
    {
        if (m_metricsFamily == resolved.Family)
        {
            return &m_metrics;
        }

        UINT32 index = 0;
        BOOL exists = FALSE;
        winrt::com_ptr<IDWriteFontFamily> family;
        winrt::com_ptr<IDWriteFont> font;

        if (!resolved.Collection
            || FAILED(resolved.Collection->FindFamilyName(resolved.Family.c_str(), &index, &exists)) || !exists
            || FAILED(resolved.Collection->GetFontFamily(index, family.put()))
            || FAILED(family->GetFirstMatchingFont(DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_STRETCH_NORMAL, DWRITE_FONT_STYLE_NORMAL, font.put())))
        {
            return nullptr;
        }

        font->GetMetrics(&m_metrics);
        m_metricsFamily = resolved.Family;
        return &m_metrics;
    }

#pragma endregion

    Telegram::Native::PictureLoaderStats PictureLoader::GetStats()
    {
        auto stats = m_stats;

        {
            std::lock_guard const guard(m_lock);
            stats.Playing = static_cast<int32_t>(m_animations.size());
            stats.Passes = m_passes;
        }

        stats.Pictures = static_cast<int32_t>(m_pictures.size());

        winrt::com_ptr<IDXGIAdapter> adapter;
        auto const device = m_owner->m_d3dDevice.try_as<IDXGIDevice>();

        if (device && SUCCEEDED(device->GetAdapter(adapter.put())))
        {
            if (auto const adapter3 = adapter.try_as<IDXGIAdapter3>())
            {
                for (auto group : { DXGI_MEMORY_SEGMENT_GROUP_LOCAL, DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL })
                {
                    DXGI_QUERY_VIDEO_MEMORY_INFO info{};
                    if (SUCCEEDED(adapter3->QueryVideoMemoryInfo(0, group, &info)))
                    {
                        stats.VideoMemory += info.CurrentUsage;
                    }
                }
            }
        }

        // The longest since the last time it was asked.
        m_stats.LongestDraw = 0;
        return stats;
    }
}
