package com.dexium.engine;

import com.dexium.engine.IEngineCallback;

// The engine as a Shizuku user service (runs as the shell user).
interface IEngine {
    void start(in Bundle config, IEngineCallback callback) = 1;
    void stop() = 2;
    // Called by Shizuku when the service is unbound.
    void destroy() = 16777114;
}
