package com.dexium.engine;

import android.content.Context;
import android.os.Bundle;
import android.os.RemoteException;

/** The engine as a Shizuku user service: the app starts wireless sessions through it. */
public class EngineService extends IEngine.Stub {
    private Engine engine;
    private Thread thread;

    public EngineService() {
        Workarounds.apply();
    }

    // Shizuku 13+ can pass a context; the engine uses its own shell identity either way.
    public EngineService(Context context) {
        this();
    }

    @Override
    public synchronized void start(Bundle config, IEngineCallback callback) {
        stop();
        EngineConfig cfg = EngineConfig.fromBundle(config);
        engine = new Engine(cfg, (state, message) -> {
            try {
                if (callback != null) callback.onState(state, message);
            } catch (RemoteException ignored) {
            }
        });
        Engine e = engine;
        thread = new Thread(e::run, "engine");
        thread.start();
    }

    @Override
    public synchronized void stop() {
        if (engine != null) engine.stop();
        if (thread != null) {
            try {
                thread.join(3000);
            } catch (InterruptedException ignored) {
            }
        }
        engine = null;
        thread = null;
    }

    @Override
    public void destroy() {
        stop();
        System.exit(0);
    }
}
