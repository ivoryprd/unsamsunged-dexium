package com.dexium.engine;

import android.view.KeyEvent;

import com.dexium.protocol.Handshake;
import com.dexium.protocol.Protocol;
import com.dexium.protocol.RecordChannel;
import com.dexium.protocol.SessionKeys;
import com.dexium.protocol.Wire;

import java.io.EOFException;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.Socket;

/**
 * One DeX session: connects to the PC, creates the DeX display, streams it with audio, and applies
 * the PC's keyboard, mouse and clipboard. Runs with shell privileges (adb or Shizuku).
 */
public final class Engine {
    public static final int STATE_CONNECTING = 1, STATE_RUNNING = 2, STATE_STOPPED = 3, STATE_FAILED = 4;

    public interface Listener {
        void onState(int state, String message);
    }

    private static final int STATUS_INFO = 0, STATUS_WARNING = 1, STATUS_ERROR = 2;

    private final EngineConfig cfg;
    private final Listener listener;
    private volatile boolean stopping;
    private volatile Socket controlSocket;
    private RecordChannel control;

    private DesktopSettings settings;
    private VideoStreamer streamer;
    private VideoEncoder encoder;
    private DisplayHost display;
    private AudioCapture audio;
    private InputInjector input;
    private UhidKeyboard uhid;
    private ClipboardSync clipboard;
    private boolean screenOff;
    private int codec, pcCodecMask, fps;
    private String stopReason = "session ended";

    public Engine(EngineConfig cfg, Listener listener) {
        this.cfg = cfg;
        this.listener = listener;
    }

    public void stop() {
        stopping = true;
        Socket s = controlSocket;
        if (s != null) {
            try {
                if (control != null) control.write(new Wire.Writer().u8(Protocol.P_BYE).str16("stopped on the phone").toByteArray());
            } catch (IOException ignored) {
            }
            try {
                s.close();
            } catch (IOException ignored) {
            }
        }
    }

    private Socket connect() throws IOException {
        Socket s = new Socket();
        s.connect(new InetSocketAddress(cfg.host, cfg.port), 8000);
        s.setTcpNoDelay(true);
        return s;
    }

    /** Runs the session to the end. Returns 0 on a normal end. */
    public int run() {
        DesktopSettings.restoreLeftovers();
        listener.onState(STATE_CONNECTING, "Connecting to " + cfg.host);
        try {
            controlSocket = connect();
            control = new RecordChannel(controlSocket);
            SessionKeys keys = Handshake.runPhone(control, cfg.phoneId, cfg.phoneName, cfg.authMode, cfg.encrypt, false,
                    (pcId, pcName, status) -> cfg.psk);
            Wire.Reader r = new Wire.Reader(control.read());
            if (r.u8() != Protocol.C_CLIENT_CONFIG) throw new IOException("unexpected first message from the PC");
            int reqW = r.u16(), reqH = r.u16(), reqDpi = r.u16();
            pcCodecMask = r.u8();
            int acodecMask = r.u8();
            long maxBitrate = r.i32() & 0xFFFFFFFFL;
            int pcFps = r.u8();
            Ln.i("PC " + keys.pcName + " wants " + reqW + "x" + reqH + " @" + reqDpi + " dpi");

            startSession(keys, reqW, reqH, reqDpi, acodecMask, maxBitrate, pcFps);
            listener.onState(STATE_RUNNING, "DeX is on " + keys.pcName);
            controlLoop();
            return 0;
        } catch (Handshake.Failure f) {
            stopReason = f.getMessage();
            listener.onState(STATE_FAILED, f.getMessage());
            return 2;
        } catch (Exception e) {
            if (stopping) return 0;
            Ln.e("session failed", e);
            stopReason = e instanceof EOFException ? "the PC closed the connection" : String.valueOf(e.getMessage());
            listener.onState(STATE_FAILED, stopReason);
            return 1;
        } finally {
            teardown();
            listener.onState(STATE_STOPPED, stopReason);
        }
    }

    private void startSession(SessionKeys keys, int reqW, int reqH, int reqDpi, int acodecMask, long maxBitrate, int pcFps)
            throws Exception {
        settings = new DesktopSettings();
        settings.startWatchdog();
        if (cfg.desktopSettings) settings.applyDesktopMode();
        if (cfg.screenOff) settings.keepAwake();

        int w = reqW, h = reqH;
        if (!cfg.resolution.equals("pc") || w == 0 || h == 0) {
            String[] wh = (cfg.resolution.equals("pc") ? "1920x1080" : cfg.resolution).split("x");
            w = Integer.parseInt(wh[0]);
            h = Integer.parseInt(wh[1]);
        }
        int dpi = cfg.dpi > 0 ? cfg.dpi : reqDpi > 0 ? reqDpi : 160;
        codec = VideoEncoder.chooseCodec(cfg.codec, pcCodecMask == 0 ? Protocol.VCODEC_MASK_H264 : pcCodecMask);
        fps = pcFps > 0 ? Math.min(pcFps, cfg.maxFps) : cfg.maxFps;
        int[] size = VideoEncoder.fitSize(codec, w, h);
        int bitrate = cfg.defaultBitrate(size[0], size[1]);
        if (maxBitrate > 0) bitrate = (int) Math.min(bitrate, maxBitrate);

        Socket videoSocket = connect();
        videoSocket.setSendBufferSize(256 * 1024);
        RecordChannel videoChannel = new RecordChannel(videoSocket);
        Handshake.attach(videoChannel, keys, Protocol.CHANNEL_VIDEO);
        streamer = new VideoStreamer(videoChannel);
        encoder = VideoEncoder.create(codec, size[0], size[1], bitrate, fps, streamer);
        display = DisplayHost.create(cfg, settings, size[0], size[1], dpi, encoder.surface());
        encoder.start();

        if (cfg.audio && acodecMask != 0) {
            try {
                Socket audioSocket = connect();
                RecordChannel audioChannel = new RecordChannel(audioSocket);
                Handshake.attach(audioChannel, keys, Protocol.CHANNEL_AUDIO);
                boolean opus = cfg.audioCodec.equals("opus") && (acodecMask & Protocol.ACODEC_MASK_OPUS) != 0;
                audio = new AudioCapture(audioChannel, opus);
                if (!audio.start()) {
                    audioChannel.close();
                    audio = null;
                    status(STATUS_WARNING, "The phone's sound can't be captured; it stays on the phone");
                }
            } catch (IOException e) {
                Ln.w("audio channel failed", e);
            }
        }

        input = new InputInjector(display.id());
        if (cfg.keyboard.equals("uhid")) {
            uhid = new UhidKeyboard();
            if (!uhid.open()) uhid = null;
        }
        try {
            clipboard = new ClipboardSync(text -> send(new Wire.Writer().u8(Protocol.P_CLIPBOARD).str32(text).toByteArray()));
            clipboard.start();
        } catch (Exception e) {
            Ln.w("clipboard sync unavailable", e);
        }

        boolean dex = display.waitForDesktop(cfg.launcher);
        int flags = (dex ? Protocol.SESSION_FLAG_DEX : 0) | (audio != null ? Protocol.SESSION_FLAG_AUDIO : 0)
                | (uhid != null ? Protocol.SESSION_FLAG_HID_KEYBOARD : 0);
        send(new Wire.Writer().u8(Protocol.P_SESSION).u16(display.width()).u16(display.height()).u16(display.dpi())
                .i32(display.id()).u8(flags).str16(android.os.Build.MANUFACTURER + " " + android.os.Build.MODEL).toByteArray());
        if (!dex) Ln.w("DeX didn't start on display " + display.id() + ":\n" + display.describeContents());

        if (cfg.screenOff) {
            screenOff = PowerControl.setPhoneScreen(false);
            if (!screenOff) status(STATUS_INFO, "Couldn't turn the phone's screen off");
        }
    }

    private void send(byte[] msg) {
        try {
            control.write(msg);
        } catch (IOException e) {
            Ln.w("control send failed: " + e);
        }
    }

    private void status(int level, String text) {
        send(new Wire.Writer().u8(Protocol.P_STATUS).u8(level).str16(text).toByteArray());
    }

    private void controlLoop() throws IOException {
        while (!stopping) {
            byte[] msg;
            try {
                msg = control.read();
            } catch (EOFException e) {
                stopReason = "the PC disconnected";
                return;
            }
            if (msg.length == 0) continue;
            Wire.Reader r = new Wire.Reader(msg);
            int type = r.u8();
            switch (type) {
                case Protocol.C_KEYBOARD: {
                    byte[] report = r.bytes(8);
                    if (uhid != null) uhid.report(report);
                    else input.keyboardReport(report);
                    break;
                }
                case Protocol.C_CONSUMER:
                    input.consumer(r.u16());
                    break;
                case Protocol.C_MOUSE_MOVE: {
                    int x = r.i32(), y = r.i32();
                    input.mouseMove(x, y);
                    break;
                }
                case Protocol.C_MOUSE_BUTTON: {
                    boolean down = r.u8() != 0;
                    int button = r.i32(), x = r.i32(), y = r.i32();
                    input.mouseButton(down, button, x, y);
                    break;
                }
                case Protocol.C_SCROLL: {
                    int x = r.i32(), y = r.i32();
                    float h = r.f32(), v = r.f32();
                    input.scroll(x, y, h, v);
                    break;
                }
                case Protocol.C_HOVER_EXIT:
                    input.hoverExit(r.i32(), r.i32());
                    break;
                case Protocol.C_RESIZE:
                    resize(r.u16(), r.u16(), r.u16());
                    break;
                case Protocol.C_SET_CLIPBOARD: {
                    boolean paste = r.u8() != 0;
                    String text = r.str32();
                    if (clipboard != null) clipboard.setText(text);
                    if (paste) {
                        input.key(KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_PASTE, 0);
                        input.key(KeyEvent.ACTION_UP, KeyEvent.KEYCODE_PASTE, 0);
                    }
                    break;
                }
                case Protocol.C_REQUEST_KEYFRAME:
                    if (encoder != null) encoder.requestKeyframe();
                    break;
                case Protocol.C_SCREEN_POWER: {
                    int mode = r.u8();
                    boolean off = mode == 2 ? !screenOff : mode == 0;
                    if (PowerControl.setPhoneScreen(!off)) screenOff = off;
                    break;
                }
                case Protocol.C_PING: {
                    long t = r.u64();
                    send(new Wire.Writer().u8(Protocol.P_PONG).u64(t).u64(System.nanoTime() / 1000).toByteArray());
                    break;
                }
                case Protocol.C_BYE:
                    stopReason = r.remaining() > 0 ? r.str16() : "the PC ended the session";
                    return;
                default:
                    break;
            }
        }
    }

    private void resize(int w, int h, int dpi) {
        if (!cfg.resolution.equals("pc") || !display.canResize()) {
            send(new Wire.Writer().u8(Protocol.P_DISPLAY).u16(display.width()).u16(display.height()).u16(display.dpi()).toByteArray());
            return;
        }
        if (cfg.dpi > 0) dpi = cfg.dpi;
        int[] size = VideoEncoder.fitSize(codec, Math.max(320, w), Math.max(240, h));
        if (size[0] == display.width() && size[1] == display.height() && dpi == display.dpi()) return;
        try {
            VideoEncoder next = VideoEncoder.create(codec, size[0], size[1], cfg.defaultBitrate(size[0], size[1]), fps, streamer);
            encoder.stop();
            display.resize(size[0], size[1], dpi, next.surface());
            encoder = next;
            encoder.start();
            Ln.i("resized to " + size[0] + "x" + size[1] + " @" + dpi);
        } catch (Exception e) {
            Ln.e("resize failed", e);
            status(STATUS_WARNING, "Couldn't change the DeX resolution");
        }
        send(new Wire.Writer().u8(Protocol.P_DISPLAY).u16(display.width()).u16(display.height()).u16(display.dpi()).toByteArray());
    }

    private void teardown() {
        if (screenOff) PowerControl.setPhoneScreen(true);
        if (input != null) input.releaseAll();
        if (clipboard != null) clipboard.stop();
        if (uhid != null) uhid.close();
        if (audio != null) audio.stop();
        if (encoder != null) encoder.stop();
        if (streamer != null) streamer.stop();
        if (display != null) display.release();
        if (settings != null) settings.restore();
        try {
            if (controlSocket != null) controlSocket.close();
        } catch (IOException ignored) {
        }
    }
}
