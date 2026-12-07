package com.dexium.engine;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import android.os.Build;
import android.os.Bundle;
import android.view.Surface;

import com.dexium.protocol.Protocol;

import java.nio.ByteBuffer;

/** Hardware video encoder fed by the DeX display's surface, tuned for latency over compression. */
final class VideoEncoder implements VideoStreamer.RateControl {
    final int codec;  // protocol fourcc
    final int width, height;
    final int bitrate;
    private final MediaCodec mediaCodec;
    private final Surface surface;
    private final VideoStreamer streamer;
    private Thread thread;
    private volatile boolean running;

    private VideoEncoder(int codec, MediaCodec mc, Surface surface, int w, int h, int bitrate, VideoStreamer streamer) {
        this.codec = codec;
        this.mediaCodec = mc;
        this.surface = surface;
        this.width = w;
        this.height = h;
        this.bitrate = bitrate;
        this.streamer = streamer;
    }

    Surface surface() {
        return surface;
    }

    static String mime(int codec) {
        if (codec == Protocol.CODEC_H265) return MediaFormat.MIMETYPE_VIDEO_HEVC;
        if (codec == Protocol.CODEC_AV1) return MediaFormat.MIMETYPE_VIDEO_AV1;
        return MediaFormat.MIMETYPE_VIDEO_AVC;
    }

    /** Best hardware encoder for the codec, or any encoder if there's no hardware one. */
    static MediaCodecInfo findEncoder(int codec) {
        String mime = mime(codec);
        MediaCodecInfo fallback = null;
        for (MediaCodecInfo info : new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()) {
            if (!info.isEncoder()) continue;
            boolean supports = false;
            for (String t : info.getSupportedTypes()) supports |= t.equalsIgnoreCase(mime);
            if (!supports) continue;
            if (info.isHardwareAccelerated()) return info;
            if (fallback == null) fallback = info;
        }
        return fallback;
    }

    /** Picks the codec: the user's choice if the PC and phone support it, else H.265 (hardware) or H.264. */
    static int chooseCodec(String preference, int pcMask) {
        int[][] order;
        switch (preference) {
            case "h265": order = new int[][] {{Protocol.CODEC_H265, Protocol.VCODEC_MASK_H265}}; break;
            case "av1": order = new int[][] {{Protocol.CODEC_AV1, Protocol.VCODEC_MASK_AV1}}; break;
            case "h264": order = new int[][] {}; break;
            default: order = new int[][] {{Protocol.CODEC_H265, Protocol.VCODEC_MASK_H265}};
        }
        for (int[] c : order) {
            if ((pcMask & c[1]) == 0) continue;
            MediaCodecInfo info = findEncoder(c[0]);
            if (info != null && info.isHardwareAccelerated()) return c[0];
        }
        return Protocol.CODEC_H264;
    }

    /** Fits a requested size to what the encoder accepts (aligned, within limits, same aspect). */
    static int[] fitSize(int codec, int w, int h) {
        MediaCodecInfo info = findEncoder(codec);
        int align = 16;
        int maxW = 3840, maxH = 2160;
        MediaCodecInfo.VideoCapabilities caps = null;
        if (info != null) {
            caps = info.getCapabilitiesForType(mime(codec)).getVideoCapabilities();
            align = Math.max(8, Math.max(caps.getWidthAlignment(), caps.getHeightAlignment()));
            maxW = caps.getSupportedWidths().getUpper();
            maxH = caps.getSupportedHeights().getUpper();
        }
        double scale = Math.min(1.0, Math.min((double) maxW / w, (double) maxH / h));
        for (int attempt = 0; attempt < 8; attempt++) {
            int fw = Math.max(align, (int) (w * scale) / align * align);
            int fh = Math.max(align, (int) (h * scale) / align * align);
            if (caps == null || caps.isSizeSupported(fw, fh)) return new int[] {fw, fh};
            scale *= 0.9;
        }
        return new int[] {1920, 1080};
    }

    static VideoEncoder create(int codec, int w, int h, int bitrate, int maxFps, VideoStreamer streamer) throws Exception {
        MediaCodecInfo info = findEncoder(codec);
        if (info == null) throw new IllegalStateException("no " + mime(codec) + " encoder");
        String mime = mime(codec);
        MediaFormat f = MediaFormat.createVideoFormat(mime, w, h);
        f.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
        f.setInteger(MediaFormat.KEY_BIT_RATE, bitrate);
        f.setInteger(MediaFormat.KEY_FRAME_RATE, Math.max(30, maxFps));
        f.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 10);
        // Re-send the last frame when the desktop is static, so the PC never waits on an old picture.
        f.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 100_000);
        if (maxFps > 0) f.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, maxFps);
        f.setInteger(MediaFormat.KEY_PRIORITY, 0);  // real time
        f.setInteger(MediaFormat.KEY_LATENCY, 1);
        f.setInteger(MediaFormat.KEY_PREPEND_HEADER_TO_SYNC_FRAMES, 1);
        f.setInteger("max-bframes", 0);
        if (Build.VERSION.SDK_INT >= 31) f.setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0);
        MediaCodecInfo.EncoderCapabilities enc = info.getCapabilitiesForType(mime).getEncoderCapabilities();
        if (enc.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)) {
            f.setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR);
        }
        MediaCodec mc = MediaCodec.createByCodecName(info.getName());
        try {
            mc.configure(f, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
        } catch (Exception e) {
            // Some encoders reject optional keys; retry with the basics only.
            Ln.w("encoder rejected the low-latency settings, retrying plain: " + e);
            mc.reset();
            MediaFormat plain = MediaFormat.createVideoFormat(mime, w, h);
            plain.setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
            plain.setInteger(MediaFormat.KEY_BIT_RATE, bitrate);
            plain.setInteger(MediaFormat.KEY_FRAME_RATE, 60);
            plain.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 10);
            plain.setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 100_000);
            mc.configure(plain, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
        }
        Surface surface = mc.createInputSurface();
        Ln.i("encoder " + info.getName() + " " + w + "x" + h + " " + bitrate / 1000 + " kb/s, max " + maxFps + " fps");
        return new VideoEncoder(codec, mc, surface, w, h, bitrate, streamer);
    }

    void start() {
        running = true;
        streamer.setEncoder(this, bitrate);
        streamer.sendConfig(codec, width, height);
        mediaCodec.start();
        thread = new Thread(this::drain, "video-encode");
        thread.start();
    }

    private void drain() {
        MediaCodec.BufferInfo bi = new MediaCodec.BufferInfo();
        byte[] buf = new byte[1 << 20];
        try {
            while (running) {
                int idx = mediaCodec.dequeueOutputBuffer(bi, 100_000);
                if (idx < 0) continue;
                try {
                    if (bi.size > 0) {
                        ByteBuffer out = mediaCodec.getOutputBuffer(idx);
                        if (out != null) {
                            if (buf.length < bi.size) buf = new byte[bi.size * 2];
                            out.position(bi.offset);
                            out.get(buf, 0, bi.size);
                            int flags = 0;
                            if ((bi.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0) flags |= Protocol.PACKET_FLAG_CONFIG;
                            if ((bi.flags & MediaCodec.BUFFER_FLAG_KEY_FRAME) != 0) flags |= Protocol.PACKET_FLAG_KEY;
                            streamer.sendPacket(flags, bi.presentationTimeUs, buf, bi.size);
                        }
                    }
                } finally {
                    mediaCodec.releaseOutputBuffer(idx, false);
                }
                if ((bi.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) break;
            }
        } catch (IllegalStateException e) {
            if (running) Ln.w("encoder stopped: " + e);
        }
    }

    @Override
    public void setBitrate(int bps) {
        try {
            Bundle b = new Bundle();
            b.putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, bps);
            mediaCodec.setParameters(b);
        } catch (IllegalStateException ignored) {
        }
    }

    @Override
    public void requestKeyframe() {
        try {
            Bundle b = new Bundle();
            b.putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0);
            mediaCodec.setParameters(b);
        } catch (IllegalStateException ignored) {
        }
    }

    void stop() {
        running = false;
        if (thread != null) {
            try {
                thread.join(500);
            } catch (InterruptedException ignored) {
            }
        }
        try {
            mediaCodec.stop();
        } catch (Exception ignored) {
        }
        mediaCodec.release();
        surface.release();
    }
}
