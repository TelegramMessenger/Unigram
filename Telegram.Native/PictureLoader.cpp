#include "pch.h"
#include "PictureLoader.h"
#if __has_include("PictureLoader.g.cpp")
#include "PictureLoader.g.cpp"
#endif

#include "BufferSurface.h"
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

                {
                    std::lock_guard const guard(m_lock);
                    m_loading.push_back(picture);
                }

                SubmitThreadpoolWork(m_work);
            }

            picture->background = mask;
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
        Forget(user.animation);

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

    void PictureLoader::SetAnimation(uint64_t id, hstring const& filePath, int32_t size)
    {
        auto found = m_users.find(id);
        auto const pixelSize = static_cast<int32_t>(std::lround(size * m_scale));

        if (found == m_users.end() || m_closed || pixelSize <= 0)
        {
            return;
        }

        auto& user = found->second;
        auto key = std::wstring(filePath) + L"|" + std::to_wstring(pixelSize);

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
            auto surface = m_owner->CreateFrameSurface(m_device, pixelSize, pixelSize, 0);
            if (surface == nullptr)
            {
                return;
            }

            animation = std::make_shared<Animation>();
            animation->key = key;
            animation->path = filePath;
            animation->side = pixelSize;
            animation->surface.copy_from(winrt::get_self<FrameSurface>(surface));
            animation->brush = CreateBrush(surface.Surface());

            {
                std::lock_guard const guard(m_lock);
                m_animations.emplace(key, animation);
            }

            if (!m_thread.joinable())
            {
                m_thread = std::thread(&PictureLoader::Run, this);
            }

            SetEvent(m_signal.get());
        }

        animation->users++;

        Forget(user);
        user.animation = animation;
        user.visual.Brush(animation->brush);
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
        Forget(user.animation);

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

    // Keeps time and nothing else: on each tick it hands the animations whose next frame is due to
    // the pool. 60 a second at most, whatever the display's rate.
    void PictureLoader::Run()
    {
        auto const interval = Frequency() / 60;
        int64_t next = 0;

        while (!m_closed)
        {
            bool idle;

            {
                std::lock_guard const guard(m_lock);
                idle = m_animations.empty();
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

            {
                std::lock_guard const guard(m_lock);
                size_t due = 0;

                for (auto const& [key, animation] : m_animations)
                {
                    if (animation->turn == Turn::Clock && Advance(*animation, time))
                    {
                        animation->turn = Turn::Pool;
                        m_due.push_back(animation);
                        due++;
                    }
                }

                items = (due + c_batch - 1) / c_batch;
                m_decoding += due;
                m_passes += due > 0 ? 1 : 0;
            }

            for (size_t i = 0; i < items; i++)
            {
                SubmitThreadpoolWork(m_work);
            }
        }
    }

    // Whether a frame is due, which it then leaves in target.
    bool PictureLoader::Advance(Animation& animation, int64_t time)
    {
        if (animation.source == nullptr)
        {
            // Total is negative once it has been tried and could not be loaded.
            return animation.total == 0;
        }

        // Held while its cache is being built: rendering a cold screenful live is the cost the
        // cache exists to avoid.
        if (winrt::get_self<LottieAnimation>(animation.source)->IsCaching())
        {
            return false;
        }

        if (animation.last != 0)
        {
            auto const elapsed = (time - animation.last) / static_cast<double>(Frequency());

            // After a gap of more than four ticks it goes on from the frame that was next, so a
            // stall plays as a pause and not as a jump.
            animation.clock = elapsed > 4.0 / 60
                ? animation.next / animation.rate
                : animation.clock + elapsed;
        }

        animation.last = time;

        // The nearest frame, not the last one to have started, which would repeat one and skip the
        // next with every millisecond of jitter when both run at the display's rate.
        auto const due = static_cast<int32_t>(std::floor(animation.clock * animation.rate + 0.5));
        if (due < animation.next)
        {
            return false;
        }

        animation.target = std::clamp(due, 0, animation.total - 1);
        animation.next = animation.target + 1;

        if (animation.next >= animation.total)
        {
            animation.next = 0;
            animation.clock -= animation.total / animation.rate;
        }

        return true;
    }

#pragma endregion

#pragma region Pool

    void CALLBACK PictureLoader::OnWork(PTP_CALLBACK_INSTANCE, void* context, PTP_WORK)
    {
        static_cast<PictureLoader*>(context)->Work();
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
                Load(*picture);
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
                Decode(*batch[i]);
            }
        }

        bool last;

        {
            std::lock_guard const guard(m_lock);

            for (size_t i = 0; i < count; i++)
            {
                m_decoded.push_back(std::move(batch[i]));
            }

            m_decoding -= count;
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
        if (animation.source == nullptr)
        {
            animation.source = LottieAnimation::LoadFromFile(animation.path, animation.side, animation.side, true, nullptr);

            if (animation.source == nullptr)
            {
                animation.total = -1;
                animation.turn = Turn::Clock;
                return;
            }

            auto const source = winrt::get_self<LottieAnimation>(animation.source);
            animation.rate = source->FrameRate() > 0 ? source->FrameRate() : 60;
            animation.total = std::max(source->TotalFrame(), 1);
            animation.target = 0;
            animation.next = animation.total > 1 ? 1 : 0;
            animation.frame = BufferSurface::Create(static_cast<uint32_t>(animation.side * animation.side * 4));
        }

        winrt::get_self<LottieAnimation>(animation.source)->RenderSync(animation.frame, animation.target);

        animation.ready = Now();
        animation.turn = Turn::Drawing;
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
            if (picture->kind == Kind::Text)
            {
                m_newPictures.push_back(picture);
            }
            else
            {
                std::lock_guard const guard(m_lock);
                m_loading.push_back(picture);
                loads++;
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
        if ((!text && picture.pixels.empty()) || picture.side <= 0)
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
