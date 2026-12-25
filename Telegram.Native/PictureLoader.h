#pragma once

#include "PictureLoader.g.h"

#include "CachedVideoAnimation.h"
#include "FrameSurface.h"
#include "LottieAnimation.h"
#include "ParticlesAnimation.h"

#include <atomic>
#include <deque>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <tuple>
#include <unordered_map>
#include <vector>

#include <D2d1_3.h>
#include <D3d11_4.h>
#include <Dwrite_1.h>
#include <wincodec.h>

namespace winrt::Telegram::Native::implementation
{
    struct Direct2DDevice;
    struct ResolvedFontFamily;

    struct PictureLoader : PictureLoaderT<PictureLoader>
    {
        PictureLoader(winrt::com_ptr<Direct2DDevice> const& device, winrt::UIXaml::UIElement const& element);
        ~PictureLoader();

        bool IsSupported() const noexcept { return m_supported; }

        hstring FontFamily() const { return m_family; }
        void FontFamily(hstring const& value) { m_family = value; }

        double RasterizationScale() const noexcept { return m_scale; }
        void RasterizationScale(double value) noexcept { m_scale = value > 0 ? value : 1; }

        uint64_t Create(uint64_t id);

        void SetPhoto(uint64_t id, hstring const& filePath, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size);
        void SetThumbnail(uint64_t id, int64_t key, array_view<uint8_t const> data, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size);
        void SetText(uint64_t id, hstring const& text, double fontSize, int32_t fontWeight, double marginTop, double marginBottom, Windows::UI::Color topColor, Windows::UI::Color bottomColor, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size);
        void SetOutline(uint64_t id, int64_t key, hstring const& svgPath, int32_t width, int32_t height, int32_t size);
        void SetSticker(uint64_t id, hstring const& filePath, Telegram::Native::PictureFormat format, int32_t size, int32_t plays);
        void SetColor(uint64_t id, Windows::UI::Color color);
        void SetParticles(uint64_t id, Windows::UI::Color color, int32_t size);
        void SetPlayable(uint64_t id, bool playable);

        bool IsPaused() const noexcept { return m_paused; }
        void IsPaused(bool value);

        void Clear(uint64_t id);
        void Remove(uint64_t id);

        Telegram::Native::PictureLoaderStats GetStats();

        void Close();

    private:
        // Whose turn it is with an animation's buffer. Only the owner touches the rest of it, so
        // none of it needs a lock: the clock hands it to the pool, the pool to the UI thread, and
        // the UI thread back to the clock once the frame is drawn. That last step is also what
        // stops the decoding while nothing is being drawn.
        enum class Turn
        {
            Clock,
            Pool,
            Drawing
        };

        // What the clock does with an animation on a tick.
        enum class Step
        {
            Wait,
            Decode,
            Show
        };

        struct Animation
        {
            std::wstring key;
            hstring path;
            Telegram::Native::PictureFormat format{};
            int32_t side = 0;
            int32_t users = 0;
            int32_t plays = 0;
            int32_t loops = 0;

            Telegram::Native::LottieAnimation source{ nullptr };
            Telegram::Native::CachedVideoAnimation video{ nullptr };
            Telegram::Native::ParticlesAnimation particles{ nullptr };
            // Particles have no file, only this.
            Windows::UI::Color color{};
            winrt::Windows::Storage::Streams::IBuffer frame{ nullptr };
            // What a video decodes into when its frames are not the surface's square.
            winrt::Windows::Storage::Streams::IBuffer decoded{ nullptr };
            int32_t width = 0;
            int32_t height = 0;
            winrt::com_ptr<FrameSurface> surface;
            winrt::UIComposition::CompositionSurfaceBrush brush{ nullptr };

            double rate = 60;
            int32_t total = 0;
            int32_t next = 0;
            int32_t target = 0;
            double clock = 0;
            int64_t last = 0;
            int64_t ready = 0;

            // A video's frame is timed by the file, which says when only once it is decoded, so the
            // frame waits here for its time.
            bool pending = false;
            bool pendingCompleted = false;
            bool pendingWrapped = false;
            bool loopEnded = false;
            double pendingDue = 0;
            double pendingSeconds = 0;
            double lastPosition = 0;
            double frameDuration = 0;
            int32_t index = 0;

            // The UI thread's: whether a frame is on its surface, before which a visual keeps what it showed.
            bool drawn = false;

            std::atomic<Turn> turn{ Turn::Clock };
            std::atomic<bool> closed{ false };
            // Never due again: a still, one that failed, or the end of its last play.
            std::atomic<bool> done{ false };
            // Its first frame is decoded, which is the only one decoded while it does not play.
            std::atomic<bool> framed{ false };
            // The visuals that show it on screen.
            std::atomic<int32_t> playing{ 0 };
            // What plays once has started, and goes on to its end.
            std::atomic<bool> running{ false };
        };

        enum class Kind
        {
            Photo,
            Thumbnail,
            Text,
            Outline
        };

        // Shared by every visual that shows the same thing at the same size. The UI thread's, but
        // for path, data, side and pixels while it is on the pool, which has it alone then.
        struct Picture
        {
            std::wstring key;
            Kind kind{};
            hstring path;
            std::vector<uint8_t> data;
            hstring text;
            hstring family;
            float fontSize = 0;
            int32_t weight = 400;
            float marginTop = 0;
            float marginBottom = 0;
            Windows::UI::Color top{};
            Windows::UI::Color bottom{};
            Telegram::Native::PictureShape shape{};
            double radius = 0;
            int32_t size = 0;
            double scale = 1;
            // The box an outline's path is in.
            int32_t width = 0;
            int32_t height = 0;
            // The surface's pixels, which for a thumbnail are its own and known once it is decoded.
            int32_t side = 0;
            int32_t users = 0;
            bool drawn = false;
            // From when it is handed to the pool until its pixels are drawn.
            bool loading = false;

            std::vector<uint8_t> pixels;
            winrt::UIComposition::CompositionDrawingSurface surface{ nullptr };
            winrt::UIComposition::CompositionSurfaceBrush brush{ nullptr };
            winrt::UIComposition::CompositionBrush background{ nullptr };

            std::atomic<bool> closed{ false };
        };

        struct Mask
        {
            Telegram::Native::PictureShape shape{};
            float radius = 0;
            int32_t side = 0;
            winrt::UIComposition::CompositionDrawingSurface surface{ nullptr };
            winrt::UIComposition::CompositionSurfaceBrush brush{ nullptr };
        };

        // What one visual shows, and what it will show once that is drawn.
        struct User
        {
            winrt::UIComposition::SpriteVisual visual{ nullptr };
            winrt::UIComposition::SpriteVisual text{ nullptr };
            std::shared_ptr<Picture> shown;
            std::shared_ptr<Picture> next;
            std::shared_ptr<Animation> animation;
            Windows::UI::Color color{};
            bool playable = false;
            winrt::UIComposition::CompositionColorBrush tint{ nullptr };
            winrt::UIComposition::CompositionMaskBrush tinted{ nullptr };
        };

        std::shared_ptr<Picture> Describe(Kind kind, Telegram::Native::PictureShape shape, double cornerRadius, int32_t size);
        void Set(uint64_t id, std::shared_ptr<Picture> const& wanted);
        void Show(User& user, std::shared_ptr<Picture> const& picture);
        void Forget(std::shared_ptr<Picture>& picture);
        void Forget(std::shared_ptr<Animation>& animation);
        void Forget(User& user);
        std::shared_ptr<Mask> const& GetMask(Picture const& picture);
        winrt::UIComposition::CompositionDrawingSurface CreateSurface(int32_t side);
        winrt::UIComposition::CompositionSurfaceBrush CreateBrush(winrt::UIComposition::CompositionDrawingSurface const& surface);

        template<typename T>
        void Play(uint64_t id, std::wstring const& key, int32_t side, T&& describe);
        void Paint(User& user);
        void Stop(User& user);
        bool Due(Animation const& animation) const noexcept;
        void ShowAnimation(User& user);
        HRESULT DrawOutline(ID2D1DeviceContext* context, Picture const& picture);

        void Run();
        Step Advance(Animation& animation, int64_t time);
        Step AdvanceVideo(Animation& animation);
        Step Present(Animation& animation);

        static void CALLBACK OnWork(PTP_CALLBACK_INSTANCE, void* context, PTP_WORK);
        void Work();
        void RunSafely() noexcept;
        void Decode(Animation& animation);
        void DecodeLottie(Animation& animation);
        void DecodeVideo(Animation& animation);
        void DecodeWebP(Animation& animation);
        void DecodeParticles(Animation& animation);
        static void Fail(Animation& animation);
        void Load(Picture& picture);

        void Post();
        void Invalidate();
        void OnRender();
        void OnRenderingDeviceReplaced(winrt::UIComposition::CompositionGraphicsDevice const&, winrt::UIComposition::RenderingDeviceReplacedEventArgs const&);
        void Redraw();

        bool Draw(Picture& picture);
        bool Draw(Mask& mask);
        HRESULT DrawInitials(ID2D1DeviceContext* context, Picture const& picture);
        DWRITE_FONT_METRICS const* GetLineMetrics(ResolvedFontFamily const& resolved);

        template<typename T>
        bool DrawInto(winrt::UIComposition::CompositionDrawingSurface const& surface, T&& draw);

        winrt::com_ptr<Direct2DDevice> m_owner;
        winrt::UIXaml::UIElement m_element;
        winrt::UIDispatching::DispatcherQueue m_queue{ nullptr };
        winrt::UIComposition::Compositor m_compositor{ nullptr };
        winrt::UIComposition::CompositionGraphicsDevice m_device{ nullptr };
        winrt::event_token m_deviceReplaced{};

        bool m_supported = false;
        bool m_callback = false;
        hstring m_family;

        std::wstring m_metricsFamily;
        DWRITE_FONT_METRICS m_metrics{};
        double m_scale = 1;

        // The UI thread's, as are the lists below, which the next frame empties.
        std::unordered_map<uint64_t, User> m_users;
        std::vector<uint64_t> m_waiting;
        // Visuals whose animation has drawn no frame yet.
        std::vector<uint64_t> m_starting;
        std::unordered_map<std::wstring, std::shared_ptr<Picture>> m_pictures;
        std::map<std::tuple<int32_t, int32_t, int32_t>, std::shared_ptr<Mask>> m_masks;
        std::vector<std::shared_ptr<Mask>> m_newMasks;
        std::vector<std::shared_ptr<Picture>> m_newPictures;
        std::vector<std::shared_ptr<Animation>> m_drawing;
        std::vector<std::shared_ptr<Picture>> m_drawingPictures;
        Telegram::Native::PictureLoaderStats m_stats{};

        // Everything from here to m_passes is under the lock.
        std::mutex m_lock;
        std::unordered_map<std::wstring, std::shared_ptr<Animation>> m_animations;
        std::deque<std::shared_ptr<Animation>> m_due;
        std::deque<std::shared_ptr<Picture>> m_loading;
        std::vector<std::shared_ptr<Animation>> m_decoded;
        std::vector<std::shared_ptr<Picture>> m_loaded;
        size_t m_decoding = 0;
        int64_t m_passes = 0;

        std::atomic<bool> m_posted{ false };
        std::atomic<bool> m_rendering{ false };
        std::atomic<bool> m_closed{ false };
        std::atomic<bool> m_paused{ false };
        winrt::handle m_signal;
        std::thread m_thread;
        PTP_WORK m_work = nullptr;
    };
}
