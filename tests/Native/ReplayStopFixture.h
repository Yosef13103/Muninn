#pragma once

#include <chrono>
#include <future>

namespace replay_stop
{
    // Only the private test DLL includes this header. Both observers are scoped to
    // one API call on a dedicated worker. No capture thread or device is started.
    constexpr auto Watchdog = std::chrono::seconds(15);
    enum class Scenario { Stop, Revoke, Restart, ChangeGeneration };
    struct Gate
    {
        bool afterClose = false;
        std::promise<bool> paused;
        std::shared_mutex* pausedReader = nullptr;
        std::promise<void> resume;
        std::promise<void> stopReached;
        bool timedOut = false;
    };

    inline thread_local Gate* saving = nullptr;
    inline thread_local Gate* stopping = nullptr;

    struct Binding
    {
        Gate*& slot;
        Binding(Gate*& slot, Gate& gate) : slot(slot) { slot = &gate; }
        ~Binding() { slot = nullptr; }
    };

    // Observe entry into the real exclusive acquisition, not OS waiter state.
    // Only signal here if this exact mutex is still held shared by the paused
    // save. If the save drops it before mux, wait for qc_stop to finish instead.
    struct ObservedEngineLock : std::shared_mutex
    {
        static inline thread_local ObservedEngineLock* reader = nullptr;
        void lock_shared()
        {
            std::shared_mutex::lock_shared();
            reader = this;
        }
        void unlock_shared()
        {
            reader = nullptr;
            std::shared_mutex::unlock_shared();
        }
        void lock()
        {
            if (stopping && stopping->pausedReader == this)
            {
                stopping->stopReached.set_value();
                stopping = nullptr;
            }
            std::shared_mutex::lock();
        }
    };

    inline void PauseSave(bool afterClose)
    {
        if (!saving || saving->afterClose != afterClose) return;
        saving->pausedReader = ObservedEngineLock::reader;
        saving->paused.set_value(true);
        saving->timedOut = saving->resume.get_future().wait_for(Watchdog) != std::future_status::ready;
        saving = nullptr;
    }

    // Retain Shared exactly as a worker does. The probe packet is an owned
    // reference to the next frame, not one borrowed from the mux snapshot.
    struct Source
    {
        std::shared_ptr<qc::Engine::Shared> state;
        AVPacket* next = nullptr;
        Source() = default;
        Source(const Source&) = delete;
        Source& operator=(const Source&) = delete;
        ~Source() { av_packet_free(&next); }
        bool Seed(qc::Engine& engine, const wchar_t* input, int64_t session);
        void AnchorClock();
        bool Push(int generation, int64_t source);
        bool Closed() const;
        void Revoke();
        void ChangeGeneration();
    };
}
