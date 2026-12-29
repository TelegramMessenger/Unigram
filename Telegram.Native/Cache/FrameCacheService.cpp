#include "pch.h"

#include "FrameCacheService.h"
#include "FrameCacheReader.h"
#include "FrameCacheWriter.h"

namespace winrt::Telegram::Native::Cache
{
    FrameCacheService& FrameCacheService::Instance() noexcept
    {
        static FrameCacheService instance;
        return instance;
    }

    FrameCacheService::~FrameCacheService()
    {
        Shutdown();
    }

    FrameCacheService::BuildToken FrameCacheService::Enqueue(std::wstring path, std::weak_ptr<IFrameProducer> producer, bool unreadable)
    {
        if (path.empty() || producer.expired())
        {
            return nullptr;
        }

        std::unique_lock lock(m_lock);

        if (m_stopping)
        {
            return nullptr;
        }

        // Someone else already building this key hands back their token: a build is coming, which
        // is what the caller is really asking, and both animations then watch the same flag.
        auto existing = m_pending.find(path);
        if (existing != m_pending.end())
        {
            return existing->second;
        }

        auto token = std::make_shared<std::atomic<BuildState>>(BuildState::Pending);
        m_pending.emplace(path, token);

        m_queue.push_back({ std::move(path), std::move(producer), token, unreadable });

        if (!m_started)
        {
            m_started = true;
            m_thread = std::thread(&FrameCacheService::ThreadProc, this);
        }

        lock.unlock();
        m_signal.notify_one();

        return token;
    }

    bool FrameCacheService::IsBuilding(const std::wstring& path) const
    {
        std::lock_guard lock(m_lock);
        return m_pending.find(path) != m_pending.end();
    }

    void FrameCacheService::Shutdown()
    {
        {
            std::lock_guard lock(m_lock);
            if (!m_started)
            {
                return;
            }

            m_stopping = true;
            m_queue.clear();

            // Nothing more will be built, so nobody should still be waiting on a token.
            for (auto& pending : m_pending)
            {
                pending.second->store(BuildState::Dropped, std::memory_order_relaxed);
            }

            m_pending.clear();
        }

        m_signal.notify_all();

        if (m_thread.joinable())
        {
            m_thread.join();
        }

        m_started = false;
        m_stopping = false;
    }

    void FrameCacheService::ThreadProc()
    {
        for (;;)
        {
            Item item;

            {
                std::unique_lock lock(m_lock);
                m_signal.wait(lock, [this] { return m_stopping || !m_queue.empty(); });

                if (m_stopping)
                {
                    return;
                }

                // Newest first. A scroll queues a build per sticker it passes, and the ones the
                // user has already gone by are worth nothing: taking from the back means the queue
                // follows the scroll instead of trailing it, and the sticker on screen is not stuck
                // behind a hundred it has left. The original s_compressQueue was a std::stack for
                // this reason, and AnimatedImageLoader's own work queue is LIFO for the same one.
                //
                // The backlog is not lost, only deferred: it drains oldest-last once the scrolling
                // stops and nothing new is being queued.
                item = std::move(m_queue.back());
                m_queue.pop_back();
            }

            auto state = Build(item);

            if (item.token)
            {
                item.token->store(state, std::memory_order_relaxed);
            }

            {
                std::unique_lock lock(m_lock);
                m_pending.erase(item.path);

                if (m_queue.empty())
                {
                    lock.unlock();

                    // Nothing left to build, so the scratch is dead weight until the next one.
                    Trim();
                }
            }
        }
    }

    FrameCacheService::BuildState FrameCacheService::Build(const Item& item)
    {
        // The cancellation. A queued build whose animation has gone has rendered nothing, so
        // dropping it costs nothing - which is why cancellation only ever happens here and never
        // part-way through.
        auto producer = item.producer.lock();
        if (producer == nullptr)
        {
            return BuildState::Dropped;
        }

        auto width = producer->PixelWidth();
        auto height = producer->PixelHeight();

        auto pixels = static_cast<size_t>(width) * height * 4;
        auto scratch = FrameCacheWriter::ScratchSize(width, height);

        if (width == 0 || height == 0 || scratch == 0)
        {
            return BuildState::Finished;
        }

        // Someone else - another process, or a previous session - may have finished it since this
        // was queued. Opening is the cheapest way to ask, and it is the same check the reader does.
        FrameCacheReader existing;
        auto exists = existing.Open(item.path, width, height);

        if (exists && !item.unreadable)
        {
            return BuildState::Finished;
        }

        if (m_pixels.size() < pixels)
        {
            m_pixels.resize(pixels);
        }

        if (m_scratch.size() < scratch)
        {
            m_scratch.resize(scratch);
        }

        // Read again rather than taken on the caller's word: it may hold a file that another
        // animation has had replaced since. With the scratch size an animation would use, which is
        // the header's and can be what is wrong.
        if (exists && existing.ReadAllFrames(m_pixels.data(), pixels, m_scratch.data(), existing.MaxCompressedSize()))
        {
            return BuildState::Finished;
        }

        existing.Close();

        // Commit doesn't replace a file, so one that can't be used has to go first. If it can't be
        // deleted, stopping here saves rendering every frame for a file that would be dropped.
        if (!FileHelper::DeleteFileW(item.path.c_str()) && GetLastError() != ERROR_FILE_NOT_FOUND)
        {
            return BuildState::Finished;
        }

        if (!producer->Prepare())
        {
            return BuildState::Finished;
        }

        FrameCacheWriter writer;
        if (!writer.Begin(item.path, width, height, producer->FrameRate(), producer->Rotation()))
        {
            producer->Release();
            return BuildState::Finished;
        }

        producer->Reset();

        auto ok = true;
        float timestamp = 0;

        while (producer->NextFrame(m_pixels.data(), pixels, timestamp))
        {
            if (!writer.Write(m_pixels.data(), pixels, timestamp, m_scratch.data(), m_scratch.size()))
            {
                ok = false;
                break;
            }
        }

        producer->Release();

        if (ok)
        {
            // Commit renames into place, and fails harmlessly if another builder got there first.
            writer.Commit();
        }
        else
        {
            writer.Cancel();
        }

        return BuildState::Finished;
    }

    void FrameCacheService::Trim()
    {
        m_pixels.clear();
        m_pixels.shrink_to_fit();

        m_scratch.clear();
        m_scratch.shrink_to_fit();
    }
}
