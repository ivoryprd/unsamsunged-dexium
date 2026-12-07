package com.dexium.engine;

import android.annotation.SuppressLint;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaCodec;
import android.media.MediaFormat;
import android.media.MediaRecorder;
import android.os.Build;

import com.dexium.protocol.Protocol;
import com.dexium.protocol.RecordChannel;
import com.dexium.protocol.Wire;

import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

/**
 * Captures what the phone plays (the "remote submix", which also routes the sound away from the
 * phone's speaker to the PC) and sends it as Opus, or as raw PCM if there's no Opus encoder.
 */
final class AudioCapture {
    private static final int RATE = 48000, CHANNELS = 2;
    private static final int FRAMES = 480;  // 10 ms reads

    private final RecordChannel channel;
    private final boolean opus;
    private AudioRecord record;
    private MediaCodec encoder;
    private Thread thread;
    private volatile boolean running;

    AudioCapture(RecordChannel channel, boolean preferOpus) {
        this.channel = channel;
        this.opus = preferOpus;
    }

    @SuppressLint({"MissingPermission", "WrongConstant"})
    private AudioRecord createRecord() {
        AudioFormat fmt = new AudioFormat.Builder().setSampleRate(RATE).setChannelMask(AudioFormat.CHANNEL_IN_STEREO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build();
        int min = AudioRecord.getMinBufferSize(RATE, AudioFormat.CHANNEL_IN_STEREO, AudioFormat.ENCODING_PCM_16BIT);
        AudioRecord.Builder b = new AudioRecord.Builder().setAudioSource(MediaRecorder.AudioSource.REMOTE_SUBMIX).setAudioFormat(fmt)
                .setBufferSizeInBytes(Math.max(min, RATE * CHANNELS * 2 / 10));
        if (Build.VERSION.SDK_INT >= 31) b.setContext(FakeContext.get());
        return b.build();
    }

    /** Returns false (and logs why) if capture isn't possible on this phone. */
    boolean start() {
        try {
            record = createRecord();
            if (record.getState() != AudioRecord.STATE_INITIALIZED) throw new IllegalStateException("AudioRecord not initialized");
        } catch (Exception e) {
            Ln.w("audio capture unavailable", e);
            return false;
        }
        byte[] head = null;
        if (opus) {
            try {
                MediaFormat f = MediaFormat.createAudioFormat(MediaFormat.MIMETYPE_AUDIO_OPUS, RATE, CHANNELS);
                f.setInteger(MediaFormat.KEY_BIT_RATE, 128_000);
                encoder = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_AUDIO_OPUS);
                encoder.configure(f, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE);
                encoder.start();
            } catch (Exception e) {
                Ln.w("no Opus encoder, sending raw PCM", e);
                encoder = null;
            }
        }
        running = true;
        record.startRecording();
        thread = new Thread(encoder != null ? this::runOpus : this::runRaw, "audio");
        thread.start();
        return true;
    }

    private void sendConfig(int codec, byte[] extra) throws Exception {
        channel.write(new Wire.Writer().u8(Protocol.MEDIA_CONFIG).i32(codec).i32(RATE).u8(CHANNELS).u16(extra.length).bytes(extra)
                .toByteArray());
    }

    private void sendPacket(long ptsUs, byte[] data, int len) throws Exception {
        channel.write(new Wire.Writer().u8(Protocol.MEDIA_PACKET).u8(0).u64(ptsUs).bytes(data, 0, len).toByteArray());
    }

    private void runRaw() {
        byte[] buf = new byte[FRAMES * CHANNELS * 2];
        try {
            sendConfig(Protocol.CODEC_RAW, new byte[0]);
            while (running) {
                int n = record.read(buf, 0, buf.length);
                if (n <= 0) continue;
                sendPacket(System.nanoTime() / 1000, buf, n);  // little-endian s16, as captured
            }
        } catch (Exception e) {
            if (running) Ln.w("audio stopped: " + e);
        }
    }

    private void runOpus() {
        byte[] pcm = new byte[FRAMES * CHANNELS * 2];
        byte[] out = new byte[8192];
        MediaCodec.BufferInfo bi = new MediaCodec.BufferInfo();
        boolean configSent = false;
        try {
            while (running) {
                int n = record.read(pcm, 0, pcm.length);
                if (n > 0) {
                    int in = encoder.dequeueInputBuffer(10_000);
                    if (in >= 0) {
                        ByteBuffer ib = encoder.getInputBuffer(in);
                        ib.clear();
                        int len = Math.min(n, ib.remaining());
                        ib.put(pcm, 0, len);
                        encoder.queueInputBuffer(in, 0, len, System.nanoTime() / 1000, 0);
                    }
                }
                int idx;
                while ((idx = encoder.dequeueOutputBuffer(bi, 0)) >= 0) {
                    ByteBuffer ob = encoder.getOutputBuffer(idx);
                    if (ob != null && bi.size > 0) {
                        if (out.length < bi.size) out = new byte[bi.size];
                        ob.position(bi.offset);
                        ob.get(out, 0, bi.size);
                        if ((bi.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG) != 0) {
                            sendConfig(Protocol.CODEC_OPUS, opusHead(Arrays.copyOf(out, bi.size)));
                            configSent = true;
                        } else if (configSent) {
                            sendPacket(bi.presentationTimeUs, out, bi.size);
                        }
                    }
                    encoder.releaseOutputBuffer(idx, false);
                }
                if (idx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED && !configSent) {
                    ByteBuffer csd = encoder.getOutputFormat().getByteBuffer("csd-0");
                    if (csd != null) {
                        byte[] b = new byte[csd.remaining()];
                        csd.get(b);
                        sendConfig(Protocol.CODEC_OPUS, opusHead(b));
                        configSent = true;
                    }
                }
            }
        } catch (Exception e) {
            if (running) Ln.w("audio stopped: " + e);
        }
    }

    /**
     * Android's Opus encoder wraps its header as "AOPUSHDR" | u64 LE length | OpusHead | more
     * markers; the PC's decoder wants the plain OpusHead.
     */
    static byte[] opusHead(byte[] csd) {
        byte[] marker = "OpusHead".getBytes(StandardCharsets.US_ASCII);
        for (int i = 0; i + marker.length <= csd.length; i++) {
            boolean match = true;
            for (int k = 0; k < marker.length && match; k++) match = csd[i + k] == marker[k];
            if (!match) continue;
            int len = csd.length - i;
            if (i >= 8) {
                long l = 0;
                for (int k = 7; k >= 0; k--) l = (l << 8) | (csd[i - 8 + k] & 0xFF);
                if (l >= 19 && l <= len) len = (int) l;
            }
            return Arrays.copyOfRange(csd, i, i + len);
        }
        return csd;
    }

    void stop() {
        running = false;
        channel.close();
        if (thread != null) {
            try {
                thread.join(500);
            } catch (InterruptedException ignored) {
            }
        }
        if (record != null) {
            try {
                record.stop();
            } catch (Exception ignored) {
            }
            record.release();
        }
        if (encoder != null) {
            try {
                encoder.stop();
            } catch (Exception ignored) {
            }
            encoder.release();
        }
    }
}
