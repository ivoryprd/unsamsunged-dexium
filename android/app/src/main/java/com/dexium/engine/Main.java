package com.dexium.engine;

/**
 * Entry point when the PC starts the engine over USB:
 * {@code adb shell CLASSPATH=<apk> app_process / com.dexium.engine.Main --wired --host 127.0.0.1 --port P --token T}
 */
public final class Main {
    private Main() {}

    public static void main(String[] args) {
        Ln.toStderr = true;
        Workarounds.apply();
        EngineConfig cfg = EngineConfig.fromArgs(args);
        if (cfg.psk == null) {
            System.err.println("usage: --host HOST --port PORT --token HEX [--encrypt] [--set key=value]...");
            System.exit(2);
        }
        Engine engine = new Engine(cfg, (state, message) -> Ln.i("state " + state + ": " + message));
        Runtime.getRuntime().addShutdownHook(new Thread(engine::stop));
        int rc = engine.run();
        System.exit(rc);
    }
}
