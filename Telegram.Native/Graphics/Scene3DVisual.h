#pragma once

#include "Graphics/Scene3DVisual.g.h"

#include "Scene3DRenderer.h"

#include <memory>
#include <optional>

namespace winrt::Telegram::Native::Graphics::implementation
{
    struct Scene3DVisual : Scene3DVisualT<Scene3DVisual>
    {
        Scene3DVisual(winrt::UIComposition::Compositor const& compositor, Graphics::Scene3DModel model, Graphics::Scene3DPalette palette);

        winrt::UIComposition::Visual Visual() const noexcept { return m_visual; }

        bool IsSpinning() const noexcept { return m_spinning.value_or(false); }
        void IsSpinning(bool value);

        bool IsDark() const noexcept { return m_dark; }
        void IsDark(bool value);

        void SetSize(float width, float height, float scale);

        Graphics::Scene3DFrame Render();
        void Stop();

        void BeginDrag();
        void Drag(float horizontal, float vertical);
        void EndDrag();
        void Tap(float x, float y);

        void Close();

    private:
        bool CreateRenderer();
        Graphics::Scene3DFrame Fail();

        // Stays the same while the renderer, and the visual it puts in here, come and go.
        winrt::UIComposition::ContainerVisual m_visual{ nullptr };

        std::unique_ptr<::Graphics3D::Scene3DRenderer> m_renderer;

        Graphics::Scene3DModel m_model;
        Graphics::Scene3DPalette m_palette;
        std::optional<bool> m_spinning;
        bool m_dark = false;

        float m_width = 0;
        float m_height = 0;
        float m_scale = 1;

        bool m_failed = false;
        bool m_closed = false;
    };
}

namespace winrt::Telegram::Native::Graphics::factory_implementation
{
    struct Scene3DVisual : Scene3DVisualT<Scene3DVisual, implementation::Scene3DVisual>
    {
    };
}
