#include "pch.h"
#include "Scene3DVisual.h"
#if __has_include("Graphics/Scene3DVisual.g.cpp")
#include "Graphics/Scene3DVisual.g.cpp"
#endif

#include "Scene3DPanel.h"

namespace winrt::Telegram::Native::Graphics::implementation
{
    Scene3DVisual::Scene3DVisual(winrt::UIComposition::Compositor const& compositor, Graphics::Scene3DModel model, Graphics::Scene3DPalette palette)
        : m_visual(compositor.CreateContainerVisual())
        , m_model(model)
        , m_palette(palette)
    {
    }

    void Scene3DVisual::IsSpinning(bool value)
    {
        m_spinning = value;

        if (m_renderer != nullptr)
        {
            m_renderer->SetSpinning(value);
        }
    }

    void Scene3DVisual::IsDark(bool value)
    {
        m_dark = value;

        if (m_renderer != nullptr)
        {
            m_renderer->SetDark(value);
        }
    }

    void Scene3DVisual::SetSize(float width, float height, float scale)
    {
        m_width = width;
        m_height = height;
        m_scale = scale;

        if (m_renderer != nullptr)
        {
            m_renderer->SetSize(width, height, scale);
        }
    }

    bool Scene3DVisual::CreateRenderer()
    {
        m_renderer = std::make_unique<::Graphics3D::Scene3DRenderer>(CreateScene(m_model));

        if (!m_renderer->AttachSurface(m_visual))
        {
            return false;
        }

        if (m_spinning.has_value())
        {
            m_renderer->SetSpinning(*m_spinning);
        }

        if (m_palette != Graphics::Scene3DPalette::Default)
        {
            m_renderer->SetVariant(static_cast<int>(m_palette));
        }

        m_renderer->SetDark(m_dark);
        m_renderer->SetSize(m_width, m_height, m_scale);
        m_renderer->Start();
        return true;
    }

    Graphics::Scene3DFrame Scene3DVisual::Render()
    {
        if (m_closed || m_failed)
        {
            return m_failed ? Graphics::Scene3DFrame::Failed : Graphics::Scene3DFrame::None;
        }

        try
        {
            // Everything the renderer holds came from the device that is gone.
            if (m_renderer != nullptr && m_renderer->WasReplaced() && !m_renderer->HasFailed())
            {
                Stop();
            }

            if (m_renderer == nullptr && !CreateRenderer())
            {
                return Fail();
            }

            // Also true for the few frames skipped while the scene loads, which then commit nothing.
            const bool drawn = m_renderer->RenderFrame();

            if (m_renderer->HasFailed())
            {
                return Fail();
            }

            return drawn ? Graphics::Scene3DFrame::Drawn : Graphics::Scene3DFrame::None;
        }
        catch (...)
        {
            ::Graphics3D::LogException(L"Scene3D: visual");
            return Fail();
        }
    }

    Graphics::Scene3DFrame Scene3DVisual::Fail()
    {
        m_failed = true;
        Stop();
        return Graphics::Scene3DFrame::Failed;
    }

    void Scene3DVisual::Stop()
    {
        if (m_renderer != nullptr)
        {
            m_renderer->Detach();
            m_renderer.reset();
        }
    }

    void Scene3DVisual::BeginDrag()
    {
        if (m_renderer != nullptr)
        {
            m_renderer->BeginDrag();
        }
    }

    void Scene3DVisual::Drag(float horizontal, float vertical)
    {
        if (m_renderer != nullptr)
        {
            m_renderer->Drag(horizontal, vertical);
        }
    }

    void Scene3DVisual::EndDrag()
    {
        if (m_renderer != nullptr)
        {
            m_renderer->EndDrag();
        }
    }

    void Scene3DVisual::Tap(float x, float y)
    {
        if (m_renderer != nullptr)
        {
            m_renderer->Tap(x, y);
        }
    }

    void Scene3DVisual::Close()
    {
        m_closed = true;
        Stop();
    }
}
