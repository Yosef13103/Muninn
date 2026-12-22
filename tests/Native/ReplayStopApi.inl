// Included only by the test DLL's Api.cpp. No Engine::Start, capture grant or device.
namespace replay_stop
{
    struct Result
    {
        int accepted, closed, saved, proofStatus;
    };

    bool Install(Source& source, const wchar_t* input, int64_t session)
    {
        QcConfig config{};
        config.fps = 10;
        config.bufferSeconds = 2;
        auto engine = std::make_unique<qc::Engine>(config, false, nullptr, 0, QcVideoOptions{}, nullptr, nullptr);
        if (!source.Seed(*engine, input, session)) return false;
        std::unique_lock guard(g_engineLock);
        if (g_engine) return false;
        g_engine = std::move(engine);
        return true;
    }

    struct Save
    {
        const wchar_t* output;
        const wchar_t* proof;
        QcReplaySpan span{};
        QcProofOwnership owned{};
        wchar_t error[256]{};

        int Run(Source& producer, int64_t session, int64_t source)
        {
            producer.AnchorClock();
            return qc_save_replay_epoch_range_with_proof_metadata_v1(output, 0, 900'000, L"Generated",
                session, source, &span, nullptr, nullptr, 0, 0, error, 256, proof, &owned, 1);
        }
    };

    const char* Restart(Source& old, const wchar_t* input, Save& save, Result& result)
    {
        qc_stop();
        Source fresh;
        if (!Install(fresh, input, 2)) return "Could not seed second session.";
        if (!old.Closed() || old.Push(1, 1) || fresh.Push(0, 1) || fresh.Push(1, 2))
            return "Stopped worker, stale generation or wrong source admitted video.";
        for (auto [session, source] : { std::pair{1, 1}, std::pair{2, 2} })
        {
            if (save.Run(fresh, session, source) != 0 || save.owned.status != 0 ||
                wcscmp(save.error, L"The source segment is no longer authorized or available.") != 0 ||
                GetFileAttributesW(save.output) != INVALID_FILE_ATTRIBUTES ||
                GetFileAttributesW(save.proof) != INVALID_FILE_ATTRIBUTES)
                return "Stale session or wrong source was not refused cleanly.";
        }
        result.saved = save.Run(fresh, 2, 1);
        result.proofStatus = save.owned.status;
        if (!fresh.Push(1, 1)) return "Current generation rejected video.";
        return nullptr;
    }

    const char* Race(Source& producer, Save& save, Scenario scenario, Result& result)
    {
        Gate gate;
        gate.afterClose = scenario != Scenario::Stop;
        auto paused = gate.paused.get_future();
        auto reached = gate.stopReached.get_future();
        auto saver = std::async(std::launch::async, [&] {
            Binding binding(saving, gate);
            const int status = save.Run(producer, 1, 1);
            if (saving) gate.paused.set_value(false);
            return status;
        });
        std::future<void> stopper;
        {
            // Release before either future joins, including setup failures and exceptions.
            struct Resume { Gate& gate; ~Resume() { gate.resume.set_value(); } } resume{gate};
            if (paused.wait_for(Watchdog) != std::future_status::ready) return "Save gate timed out.";
            if (!paused.get()) return "Save failed before the requested mux gate.";
            if (gate.afterClose)
            {
                if (scenario == Scenario::Revoke) producer.Revoke();
                else producer.ChangeGeneration();
            }
            else
            {
                stopper = std::async(std::launch::async, [&] {
                    Binding binding(stopping, gate);
                    qc_stop();
                    if (stopping) gate.stopReached.set_value();
                });
                if (reached.wait_for(Watchdog) != std::future_status::ready) return "Stop gate timed out.";
                reached.get();
            }
            result.closed = producer.Closed();
            result.accepted = producer.Push(1, 1);
        }
        result.saved = saver.get();
        if (stopper.valid()) stopper.get();
        if (gate.timedOut) return "Mux watchdog expired. Discard the observation.";
        result.proofStatus = save.owned.status;
        if (gate.afterClose)
        {
            if (wcscmp(save.error, L"The recording source changed before the replay could be saved.") != 0)
                return "Missing source-changed failure after invalidation.";
        }
        else if (!producer.Closed() || producer.Push(1, 1))
            return "Video still admitted after qc_stop returned.";
        return nullptr;
    }
}

extern "C" __declspec(dllexport) const char* qc_fixture_replay_stop(
    const wchar_t* input, const wchar_t* output, const wchar_t* proof,
    replay_stop::Scenario scenario, replay_stop::Result* result)
{
    try
    {
        using namespace replay_stop;
        static std::mutex serial;
        std::lock_guard guard(serial);
        Source producer;
        if (!Install(producer, input, 1)) return "Failed to seed generated H.264.";
        struct Cleanup { ~Cleanup() { qc_stop(); } } cleanup;
        Save save{output, proof};
        *result = {};
        const char* failure = scenario == Scenario::Restart ? Restart(producer, input, save, *result)
            : Race(producer, save, scenario, *result);
        if (failure) return failure;
        if (result->saved && (save.span.firstUs != 0 || save.span.lastUs != 900'000 ||
            save.span.firstSource != 1 || save.span.lastSource != 1)) return "Unexpected snapshot span.";
        return nullptr;
    }
    catch (...) { return "Native fixture exception."; }
}

// Exercise the production stereo sinks, gain and concurrent track summation
// without opening an endpoint or starting a capture engine.
extern "C" __declspec(dllexport) int qc_fixture_mixer(int firstGain, int secondGain, float* stereo)
{
    if (!stereo || firstGain < 0 || secondGain < 0 || firstGain > 22500 || secondGain > 22500) return 0;
    qc::TrackMixer mixer(0,true);
    qc::MixerSink a(mixer,qc::SampleRate,firstGain/10000.f), b(mixer,qc::SampleRate,secondGain/10000.f);
    float left[] = {.25f,0.f}, right[] = {0.f,-.25f};
    a.Push(left,1,0,false);
    b.Push(right,1,0,false);
    std::vector<float> mixed;
    mixer.Take(1,mixed);
    if (mixed.size()!=2) return 0;
    std::copy_n(mixed.begin(),2,stereo);
    return 1;
}
