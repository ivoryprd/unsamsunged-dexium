using Dexium.Core.Video;
using Dexium.Diagnostics;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using Windows.UI.Xaml.Controls;

namespace Dexium.Wired;

/// <summary>
/// Wired DeX: the phone drives a USB-C → HDMI adapter exactly as it would a monitor (DeX starts
/// natively), and a USB HDMI capture card turns that signal into a webcam-like device on the PC.
/// This class shows the capture card full-screen with the lowest-latency settings Windows offers
/// and routes the card's audio to the PC speakers.
/// </summary>
public sealed partial class CaptureCardSession : IDisposable
{
    private const string Area = "Wired";
    private const string ContainerIdProperty = "System.Devices.ContainerId";
    private MediaCapture? _capture;
    private AudioGraph? _audioGraph;
    private bool _disposed;

    public CaptureFormat? Format { get; private set; }
    public string DeviceName { get; private set; } = "";
    public string? AudioDeviceName { get; private set; }

    /// <summary>Raised when the capture device fails or is unplugged.</summary>
    public event Action<string>? Failed;

    public static async Task<IReadOnlyList<CaptureEndpoint>> FindVideoDevicesAsync() =>
        await FindAsync(DeviceClass.VideoCapture);

    public static async Task<IReadOnlyList<CaptureEndpoint>> FindAudioInputsAsync() =>
        await FindAsync(DeviceClass.AudioCapture);

    private static async Task<IReadOnlyList<CaptureEndpoint>> FindAsync(DeviceClass deviceClass)
    {
        try
        {
            var selector = DeviceInformation.GetAqsFilterFromDeviceClass(deviceClass);
            var devices = await DeviceInformation.FindAllAsync(selector, [ContainerIdProperty]);
            return devices
                .Where(d => d.IsEnabled)
                .Select(d => new CaptureEndpoint(d.Id, d.Name,
                    d.Properties.TryGetValue(ContainerIdProperty, out var c) ? c?.ToString() : null))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error(Area, $"Enumerating {deviceClass} devices failed", ex);
            return [];
        }
    }

    /// <summary>Starts previewing the capture card into <paramref name="target"/>.</summary>
    public async Task StartAsync(CaptureEndpoint video, CaptureEndpoint? audio, CapturePreference preference, CaptureElement target)
    {
        DeviceName = video.Name;
        _capture = new MediaCapture();
        _capture.Failed += OnCaptureFailed;
        await _capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            VideoDeviceId = video.Id,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            SharingMode = MediaCaptureSharingMode.ExclusiveControl,
            MemoryPreference = MediaCaptureMemoryPreference.Auto,
        });

        var controller = _capture.VideoDeviceController;
        try { controller.DesiredOptimization = MediaCaptureOptimization.LatencyThenQuality; }
        catch (Exception ex) { Log.Debug(Area, $"Latency optimization not supported: {ex.Message}"); }

        var formats = controller.GetAvailableMediaStreamProperties(MediaStreamType.VideoPreview)
            .OfType<VideoEncodingProperties>()
            .Select(p => new CaptureFormat(
                (int)p.Width, (int)p.Height,
                p.FrameRate.Denominator == 0 ? 0 : (double)p.FrameRate.Numerator / p.FrameRate.Denominator,
                p.Subtype, p))
            .ToList();
        Log.Info(Area, $"\"{video.Name}\" offers {formats.Count} formats");

        Format = CaptureFormatSelector.SelectBest(formats, preference);
        if (Format?.Tag is IMediaEncodingProperties chosen)
        {
            await controller.SetMediaStreamPropertiesAsync(MediaStreamType.VideoPreview, chosen);
            Log.Info(Area, $"Using {Format}");
        }

        target.Source = _capture;
        await _capture.StartPreviewAsync();

        if (audio is not null)
            await StartAudioPassthroughAsync(audio);
        else
            Log.Warn(Area, "No audio input matched the capture card; DeX audio will not play. Pick it in Wired settings.");
    }

    private async Task StartAudioPassthroughAsync(CaptureEndpoint audio)
    {
        try
        {
            var graphResult = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media)
            {
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
            });
            if (graphResult.Status != AudioGraphCreationStatus.Success)
            {
                Log.Warn(Area, $"Audio graph unavailable: {graphResult.Status}");
                return;
            }
            _audioGraph = graphResult.Graph;

            var output = await _audioGraph.CreateDeviceOutputNodeAsync();
            if (output.Status != AudioDeviceNodeCreationStatus.Success)
            {
                Log.Warn(Area, $"Speaker output unavailable: {output.Status}");
                return;
            }

            var device = await DeviceInformation.CreateFromIdAsync(audio.Id);
            var input = await _audioGraph.CreateDeviceInputNodeAsync(Windows.Media.Capture.MediaCategory.Media, _audioGraph.EncodingProperties, device);
            if (input.Status != AudioDeviceNodeCreationStatus.Success)
            {
                Log.Warn(Area, $"Capture card audio unavailable: {input.Status}");
                return;
            }

            input.DeviceInputNode.AddOutgoingConnection(output.DeviceOutputNode);
            _audioGraph.UnrecoverableErrorOccurred += (_, e) => Log.Warn(Area, $"Audio passthrough stopped: {e.Error}");
            _audioGraph.Start();
            AudioDeviceName = audio.Name;
            Log.Info(Area, $"Audio from \"{audio.Name}\" (latency {_audioGraph.LatencyInSamples} samples @ {_audioGraph.EncodingProperties.SampleRate} Hz)");
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Audio passthrough failed", ex);
        }
    }

    private void OnCaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        Log.Error(Area, $"Capture failed: {args.Message} (0x{args.Code:X8})");
        Failed?.Invoke(string.IsNullOrWhiteSpace(args.Message) ? "The capture card stopped." : args.Message);
    }

    /// <summary>Stops preview and audio and releases the capture card.</summary>
    public async Task StopAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _audioGraph?.Stop(); _audioGraph?.Dispose(); } catch { }
        _audioGraph = null;
        var capture = _capture;
        _capture = null;
        if (capture is null) return;
        capture.Failed -= OnCaptureFailed;
        try { await capture.StopPreviewAsync(); } catch { /* already stopped or device gone */ }
        try { capture.Dispose(); } catch { }
    }

    public void Dispose() => _ = StopAsync();
}
