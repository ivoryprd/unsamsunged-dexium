package com.dexium.fakephone;

import com.dexium.protocol.Crypto;
import com.dexium.protocol.Discovery;
import com.dexium.protocol.Handshake;
import com.dexium.protocol.Protocol;
import com.dexium.protocol.RecordChannel;
import com.dexium.protocol.SessionKeys;
import com.dexium.protocol.Wire;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Properties;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * A desktop stand-in for the phone engine. It speaks the real protocol (discovery, handshake,
 * control, video and audio channels) and streams a prepared H.264/H.265 Annex-B file and an Ogg
 * Opus file (or a generated PCM tone), so the PC client can be tested end to end without a phone.
 * It counts the input messages it receives and reports them back when the PC sets the clipboard.
 */
public final class FakePhone {
    private String host = null;
    private int port = Protocol.DEFAULT_PORT;
    private String mode = "paired";
    private String code, token;
    private boolean encrypt = true, pairOnly = false, discover = false;
    private Path state = Paths.get("fakephone-state.properties");
    private Path video, opus;
    private String videoCodec = "h264";
    private int width = 1920, height = 1080, fps = 60;
    private int seconds = 20;

    private final AtomicBoolean running = new AtomicBoolean(true);
    private final AtomicInteger keys = new AtomicInteger(), moves = new AtomicInteger(), buttons = new AtomicInteger(),
            scrolls = new AtomicInteger(), consumer = new AtomicInteger();
    private volatile boolean keyframeRequested;

    public static void main(String[] args) throws Exception {
        FakePhone p = new FakePhone();
        for (int i = 0; i < args.length; i++) {
            String a = args[i];
            switch (a) {
                case "--host": p.host = args[++i]; break;
                case "--port": p.port = Integer.parseInt(args[++i]); break;
                case "--discover": p.discover = true; break;
                case "--mode": p.mode = args[++i]; break;
                case "--code": p.code = args[++i]; break;
                case "--token": p.token = args[++i]; break;
                case "--no-encrypt": p.encrypt = false; break;
                case "--pair-only": p.pairOnly = true; break;
                case "--state": p.state = Paths.get(args[++i]); break;
                case "--video": p.video = Paths.get(args[++i]); break;
                case "--video-codec": p.videoCodec = args[++i]; break;
                case "--opus": p.opus = Paths.get(args[++i]); break;
                case "--size": {
                    String[] wh = args[++i].split("x");
                    p.width = Integer.parseInt(wh[0]);
                    p.height = Integer.parseInt(wh[1]);
                    break;
                }
                case "--fps": p.fps = Integer.parseInt(args[++i]); break;
                case "--seconds": p.seconds = Integer.parseInt(args[++i]); break;
                default: throw new IllegalArgumentException("unknown option " + a);
            }
        }
        System.exit(p.run());
    }

    private static void log(String s) {
        System.err.println("[fakephone] " + s);
    }

    private int run() throws Exception {
        Properties props = new Properties();
        if (Files.exists(state)) try (var in = Files.newInputStream(state)) { props.load(in); }
        if (!props.containsKey("phoneId")) props.setProperty("phoneId", Crypto.hex(Crypto.random(16)));
        byte[] phoneId = Crypto.unhex(props.getProperty("phoneId"));

        if (discover) {
            Discovery.Reply r = discover();
            if (r == null) {
                log("no PC answered discovery");
                return 10;
            }
            log("discovered PC \"" + r.name + "\" port " + r.port);
            port = r.port;
            if (host == null) host = "127.0.0.1";
        }
        if (host == null) host = "127.0.0.1";

        int authMode = mode.equals("pairing") ? Protocol.AUTH_PAIRING : mode.equals("token") ? Protocol.AUTH_TOKEN : Protocol.AUTH_PAIRED;
        Socket control = new Socket();
        control.connect(new InetSocketAddress(host, port), 5000);
        control.setTcpNoDelay(true);
        RecordChannel ch = new RecordChannel(control.getInputStream(), control.getOutputStream());
        SessionKeys keys;
        try {
            keys = Handshake.runPhone(ch, phoneId, "Fake Galaxy", authMode, encrypt, pairOnly, (pcId, pcName, status) -> {
                switch (authMode) {
                    case Protocol.AUTH_PAIRING: return Crypto.pairingCodeKey(code);
                    case Protocol.AUTH_TOKEN: return Crypto.unhex(token);
                    default: {
                        String k = props.getProperty("pc." + Crypto.hex(pcId));
                        return k == null ? null : Crypto.unhex(k);
                    }
                }
            });
        } catch (Handshake.Failure f) {
            log("handshake failed: " + f.getMessage());
            return 11;
        }
        log("handshake ok with \"" + keys.pcName + "\" (encrypted=" + keys.encrypted + ")");
        if (authMode == Protocol.AUTH_PAIRING) {
            props.setProperty("pc." + Crypto.hex(keys.pcId), Crypto.hex(keys.pairingKey));
            try (var out = Files.newOutputStream(state)) { props.store(out, "fake phone state"); }
            log("paired; key stored");
        }
        if (pairOnly) {
            control.close();
            return 0;
        }

        // CLIENT_CONFIG comes first.
        Wire.Reader cfg = new Wire.Reader(ch.read());
        if (cfg.u8() != Protocol.C_CLIENT_CONFIG) throw new IOException("expected CLIENT_CONFIG");
        int reqW = cfg.u16(), reqH = cfg.u16(), reqDpi = cfg.u16(), vmask = cfg.u8(), amask = cfg.u8();
        log("client config: " + reqW + "x" + reqH + " @" + reqDpi + " dpi, vcodecs " + vmask + ", acodecs " + amask);

        ch.write(new Wire.Writer().u8(Protocol.P_SESSION).u16(width).u16(height).u16(160).i32(42)
                .u8(Protocol.SESSION_FLAG_DEX | Protocol.SESSION_FLAG_AUDIO | Protocol.SESSION_FLAG_HID_KEYBOARD)
                .str16("SM-FAKE").toByteArray());

        Thread videoThread = new Thread(() -> runGuarded("video", () -> streamVideo(keys)));
        Thread audioThread = new Thread(() -> runGuarded("audio", () -> streamAudio(keys)));
        videoThread.start();
        audioThread.start();

        long end = System.currentTimeMillis() + seconds * 1000L;
        control.setSoTimeout(200);
        int result = 0;
        try {
            while (running.get() && System.currentTimeMillis() < end) {
                byte[] msg;
                try {
                    msg = ch.read();
                } catch (java.net.SocketTimeoutException e) {
                    continue;
                }
                handleControl(ch, msg);
            }
        } catch (IOException e) {
            log("control closed: " + e.getMessage());
        }
        running.set(false);
        try {
            ch.write(new Wire.Writer().u8(Protocol.P_BYE).str16("fake phone done").toByteArray());
        } catch (IOException ignored) {
        }
        control.close();
        videoThread.join(2000);
        audioThread.join(2000);
        return result;
    }

    private void handleControl(RecordChannel ch, byte[] msg) throws IOException {
        Wire.Reader r = new Wire.Reader(msg);
        int type = r.u8();
        switch (type) {
            case Protocol.C_PING: {
                long t = r.u64();
                ch.write(new Wire.Writer().u8(Protocol.P_PONG).u64(t).u64(System.nanoTime() / 1000).toByteArray());
                break;
            }
            case Protocol.C_KEYBOARD: keys.incrementAndGet(); break;
            case Protocol.C_CONSUMER: consumer.incrementAndGet(); break;
            case Protocol.C_MOUSE_MOVE: moves.incrementAndGet(); break;
            case Protocol.C_MOUSE_BUTTON: buttons.incrementAndGet(); break;
            case Protocol.C_SCROLL: scrolls.incrementAndGet(); break;
            case Protocol.C_REQUEST_KEYFRAME: keyframeRequested = true; break;
            case Protocol.C_SET_CLIPBOARD: {
                r.u8();
                String text = r.str32();
                String echo = "echo:" + text + ";keys=" + keys.get() + ";moves=" + moves.get() + ";buttons=" + buttons.get()
                        + ";scrolls=" + scrolls.get() + ";consumer=" + consumer.get();
                log("clipboard from PC: " + text + " -> " + echo);
                ch.write(new Wire.Writer().u8(Protocol.P_CLIPBOARD).str32(echo).toByteArray());
                break;
            }
            case Protocol.C_RESIZE: {
                int w = r.u16(), h = r.u16(), dpi = r.u16();
                log("resize to " + w + "x" + h + " @" + dpi);
                ch.write(new Wire.Writer().u8(Protocol.P_DISPLAY).u16(w).u16(h).u16(dpi).toByteArray());
                break;
            }
            case Protocol.C_BYE:
                log("PC said bye: " + r.str16());
                running.set(false);
                break;
            default:
                break;
        }
    }

    interface IoTask { void run() throws Exception; }

    private void runGuarded(String name, IoTask t) {
        try {
            t.run();
        } catch (Exception e) {
            if (running.get()) log(name + " stopped: " + e);
        }
    }

    private RecordChannel attach(SessionKeys keys, int channel) throws IOException {
        Socket s = new Socket();
        s.connect(new InetSocketAddress(host, port), 5000);
        s.setTcpNoDelay(true);
        RecordChannel ch = new RecordChannel(s.getInputStream(), s.getOutputStream());
        Handshake.attach(ch, keys, channel);
        return ch;
    }

    // ------------------------------------------------------------------ video

    private void streamVideo(SessionKeys keys) throws Exception {
        if (video == null) return;
        boolean hevc = videoCodec.equals("h265");
        List<byte[]> nals = splitAnnexB(Files.readAllBytes(video));
        // Group into: config (parameter sets) and access units (prefix NALs + one slice NAL).
        ByteArrayOutputStream config = new ByteArrayOutputStream(), prefix = new ByteArrayOutputStream();
        List<byte[]> frames = new ArrayList<>();
        List<Boolean> keyFlags = new ArrayList<>();
        for (byte[] nal : nals) {
            int t = hevc ? (nal[4] >> 1) & 0x3F : nal[4] & 0x1F;
            boolean param = hevc ? (t >= 32 && t <= 34) : (t == 7 || t == 8);
            boolean slice = hevc ? t < 32 : (t == 1 || t == 5);
            boolean key = hevc ? (t >= 16 && t <= 21) : t == 5;
            if (param) {
                if (frames.isEmpty()) config.write(nal);
            } else if (slice) {
                prefix.write(nal);
                frames.add(prefix.toByteArray());
                keyFlags.add(key);
                prefix.reset();
            } else {
                prefix.write(nal);
            }
        }
        log("video: " + frames.size() + " frames, config " + config.size() + " bytes");
        RecordChannel ch = attach(keys, Protocol.CHANNEL_VIDEO);
        ch.write(new Wire.Writer().u8(Protocol.MEDIA_CONFIG).i32(hevc ? Protocol.CODEC_H265 : Protocol.CODEC_H264)
                .u16(width).u16(height).toByteArray());
        sendPacket(ch, Protocol.PACKET_FLAG_CONFIG, config.toByteArray());
        long frameNs = 1_000_000_000L / fps;
        long next = System.nanoTime();
        int i = 0;
        while (running.get()) {
            if (keyframeRequested) {
                keyframeRequested = false;
                i = 0;  // the file starts with an IDR frame
            }
            if (i >= frames.size()) i = 0;
            if (i == 0) sendPacket(ch, Protocol.PACKET_FLAG_CONFIG, config.toByteArray());
            sendPacket(ch, keyFlags.get(i) ? Protocol.PACKET_FLAG_KEY : 0, frames.get(i));
            i++;
            next += frameNs;
            long sleep = next - System.nanoTime();
            if (sleep > 0) Thread.sleep(sleep / 1_000_000, (int) (sleep % 1_000_000));
        }
    }

    private static void sendPacket(RecordChannel ch, int flags, byte[] data) throws IOException {
        ch.write(new Wire.Writer().u8(Protocol.MEDIA_PACKET).u8(flags).u64(System.nanoTime() / 1000).bytes(data).toByteArray());
    }

    /** Splits an Annex-B stream into NAL units, each keeping a 4-byte start code. */
    static List<byte[]> splitAnnexB(byte[] d) {
        List<Integer> starts = new ArrayList<>();
        for (int i = 0; i + 3 <= d.length; i++) {
            if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1) {
                starts.add(i + 3);
                i += 2;
            }
        }
        List<byte[]> out = new ArrayList<>();
        for (int k = 0; k < starts.size(); k++) {
            int s = starts.get(k);
            int e = k + 1 < starts.size() ? starts.get(k + 1) - 3 : d.length;
            while (e > s && d[e - 1] == 0) e--;  // trailing zero / 4-byte start code of the next NAL
            byte[] nal = new byte[4 + e - s];
            nal[3] = 1;
            System.arraycopy(d, s, nal, 4, e - s);
            out.add(nal);
        }
        return out;
    }

    // ------------------------------------------------------------------ audio

    private void streamAudio(SessionKeys keys) throws Exception {
        RecordChannel ch = attach(keys, Protocol.CHANNEL_AUDIO);
        if (opus != null) {
            List<byte[]> packets = readOggPackets(Files.readAllBytes(opus));
            byte[] head = packets.get(0);
            if (!new String(head, 0, 8, StandardCharsets.US_ASCII).equals("OpusHead")) throw new IOException("not an Ogg Opus file");
            ch.write(new Wire.Writer().u8(Protocol.MEDIA_CONFIG).i32(Protocol.CODEC_OPUS).i32(48000).u8(2)
                    .u16(head.length).bytes(head).toByteArray());
            long next = System.nanoTime();
            int i = 2;  // skip OpusHead and OpusTags
            while (running.get()) {
                if (i >= packets.size()) i = 2;
                byte[] p = packets.get(i++);
                sendPacket(ch, 0, p);
                next += opusDurationNs(p);
                long sleep = next - System.nanoTime();
                if (sleep > 0) Thread.sleep(sleep / 1_000_000, (int) (sleep % 1_000_000));
            }
        } else {
            ch.write(new Wire.Writer().u8(Protocol.MEDIA_CONFIG).i32(Protocol.CODEC_RAW).i32(48000).u8(2).u16(0).toByteArray());
            int frames = 480;  // 10 ms
            byte[] buf = new byte[frames * 4];
            long n = 0, next = System.nanoTime();
            while (running.get()) {
                for (int f = 0; f < frames; f++, n++) {
                    short s = (short) (Math.sin(2 * Math.PI * 440 * n / 48000.0) * 6000);
                    for (int c = 0; c < 2; c++) {
                        buf[f * 4 + c * 2] = (byte) s;
                        buf[f * 4 + c * 2 + 1] = (byte) (s >> 8);
                    }
                }
                sendPacket(ch, 0, buf);
                next += 10_000_000L;
                long sleep = next - System.nanoTime();
                if (sleep > 0) Thread.sleep(sleep / 1_000_000, (int) (sleep % 1_000_000));
            }
        }
    }

    /** Duration of an Opus packet from its TOC byte (RFC 6716 section 3.1). */
    static long opusDurationNs(byte[] p) {
        int toc = p[0] & 0xFF, config = toc >> 3;
        long frameUs;
        if (config < 12) frameUs = new long[] {10000, 20000, 40000, 60000}[config & 3];
        else if (config < 16) frameUs = (config & 1) == 0 ? 10000 : 20000;
        else frameUs = new long[] {2500, 5000, 10000, 20000}[config & 3];
        int count;
        switch (toc & 3) {
            case 0: count = 1; break;
            case 3: count = p.length > 1 ? p[1] & 0x3F : 1; break;
            default: count = 2;
        }
        return frameUs * count * 1000;
    }

    /** Extracts the logical packets of a single-stream Ogg file. */
    static List<byte[]> readOggPackets(byte[] d) throws IOException {
        List<byte[]> out = new ArrayList<>();
        ByteArrayOutputStream cur = new ByteArrayOutputStream();
        int pos = 0;
        while (pos + 27 <= d.length) {
            if (d[pos] != 'O' || d[pos + 1] != 'g' || d[pos + 2] != 'g' || d[pos + 3] != 'S') throw new IOException("bad Ogg page");
            int segments = d[pos + 26] & 0xFF;
            int data = pos + 27 + segments;
            for (int s = 0; s < segments; s++) {
                int len = d[pos + 27 + s] & 0xFF;
                cur.write(d, data, len);
                data += len;
                if (len < 255) {
                    out.add(cur.toByteArray());
                    cur.reset();
                }
            }
            pos = data;
        }
        return out;
    }

    // ------------------------------------------------------------------ discovery

    private Discovery.Reply discover() throws IOException {
        byte[] nonce = Crypto.random(4);
        byte[] req = Discovery.request(nonce);
        try (DatagramSocket s = new DatagramSocket()) {
            s.setBroadcast(true);
            s.setSoTimeout(500);
            for (int attempt = 0; attempt < 6; attempt++) {
                InetAddress target = InetAddress.getByName(host != null ? host : "255.255.255.255");
                s.send(new DatagramPacket(req, req.length, target, Protocol.DISCOVERY_PORT));
                byte[] buf = new byte[512];
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                try {
                    s.receive(p);
                    Discovery.Reply r = Discovery.parseReply(p.getData(), p.getLength(), nonce);
                    if (r != null) {
                        if (host == null) host = p.getAddress().getHostAddress();
                        return r;
                    }
                } catch (java.net.SocketTimeoutException ignored) {
                }
            }
        }
        return null;
    }
}
