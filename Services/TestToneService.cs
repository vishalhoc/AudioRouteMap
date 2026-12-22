using System.Runtime.InteropServices;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

/// <summary>
/// Clean, non-blocking WASAPI stereo test-tone generator for verifying live audio paths.
/// Supports Left, Right, or Stereo sine wave (440 Hz or 1000 Hz) with smooth fade-in/fade-out.
/// </summary>
internal static unsafe class TestToneService
{
    private static int _isPlaying;

    public static (bool ok, string message) PlayTone(string endpointId, string channelMode = "stereo", float freqHz = 440f, int durationMs = 1500)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (!endpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
            return (false, "Test tone can only play on a Render (output) endpoint.");
        if (Interlocked.CompareExchange(ref _isPlaying, 1, 0) != 0)
            return (false, "A test tone is already playing.");

        freqHz = Math.Clamp(freqHz, 80f, 8000f);
        durationMs = Math.Clamp(durationMs, 300, 4000);
        string mode = (channelMode ?? "stereo").ToLowerInvariant();

        var thread = new Thread(() =>
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? dev = null;
            IAudioClient? client = null;
            IAudioRenderClient? render = null;
            IntPtr fmtPtr = IntPtr.Zero;
            IntPtr mixPtr = IntPtr.Zero;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (enumerator.GetDevice(endpointId, out dev) != 0 || dev == null) return;
                var iidAc = typeof(IAudioClient).GUID;
                if (dev.Activate(ref iidAc, 23, IntPtr.Zero, out var acObj) != 0) return;
                client = (IAudioClient)acObj;

                int sr = 48000;
                if (client.GetMixFormat(out mixPtr) == 0 && mixPtr != IntPtr.Zero)
                {
                    int mixSr = Marshal.ReadInt32(mixPtr, 4);
                    if (mixSr >= 16000 && mixSr <= 192000) sr = mixSr;
                }

                byte[] fmt = new byte[18];
                BitConverter.TryWriteBytes(fmt.AsSpan(0, 2), WasapiConstants.WAVE_FORMAT_IEEE_FLOAT);
                BitConverter.TryWriteBytes(fmt.AsSpan(2, 2), (ushort)2);
                BitConverter.TryWriteBytes(fmt.AsSpan(4, 4), (uint)sr);
                BitConverter.TryWriteBytes(fmt.AsSpan(8, 4), (uint)(sr * 8));
                BitConverter.TryWriteBytes(fmt.AsSpan(12, 2), (ushort)8);
                BitConverter.TryWriteBytes(fmt.AsSpan(14, 2), (ushort)32);
                BitConverter.TryWriteBytes(fmt.AsSpan(16, 2), (ushort)0);

                fmtPtr = Marshal.AllocHGlobal(fmt.Length);
                Marshal.Copy(fmt, 0, fmtPtr, fmt.Length);

                uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                if (client.Initialize(AudioClientShareMode.Shared, flags, 50 * 10_000L, 0, fmtPtr, IntPtr.Zero) != 0) return;

                var iidRen = WasapiConstants.IID_IAudioRenderClient;
                if (client.GetService(ref iidRen, out var renObj) != 0) return;
                render = (IAudioRenderClient)renObj;

                client.GetBufferSize(out uint bufFrames);
                if (client.Start() != 0) return;

                int totalFrames = (int)((sr * durationMs) / 1000L);
                int fadeFrames = Math.Min(totalFrames / 6, sr / 25);
                int written = 0;
                double phase = 0;
                double phaseInc = 2.0 * Math.PI * freqHz / sr;
                float gL = mode == "right" ? 0f : 0.22f;
                float gR = mode == "left" ? 0f : 0.22f;

                while (written < totalFrames)
                {
                    if (client.GetCurrentPadding(out uint pad) != 0) break;
                    uint avail = bufFrames > pad ? bufFrames - pad : 0;
                    int chunk = (int)Math.Min(avail, (uint)(totalFrames - written));
                    if (chunk > 0 && render.GetBuffer((uint)chunk, out IntPtr pData) == 0 && pData != IntPtr.Zero)
                    {
                        float* dst = (float*)pData;
                        for (int i = 0; i < chunk; i++)
                        {
                            int idx = written + i;
                            float env = 1f;
                            if (idx < fadeFrames) env = idx / (float)fadeFrames;
                            else if (idx > totalFrames - fadeFrames) env = (totalFrames - idx) / (float)fadeFrames;
                            float s = (float)Math.Sin(phase) * env;
                            phase += phaseInc;
                            dst[i * 2] = s * gL;
                            dst[i * 2 + 1] = s * gR;
                        }
                        render.ReleaseBuffer((uint)chunk, 0);
                        written += chunk;
                    }
                    Thread.Sleep(5);
                }

                Thread.Sleep(80); // let final buffer drain cleanly
                client.Stop();
            }
            catch (Exception ex) { AppLog.Trace("TestToneService#1", ex); }
            finally
            {
                if (render != null) try { Marshal.ReleaseComObject(render); } catch (Exception ex) { AppLog.Trace("TestToneService#2", ex); }
                if (client != null) try { Marshal.ReleaseComObject(client); } catch (Exception ex) { AppLog.Trace("TestToneService#3", ex); }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch (Exception ex) { AppLog.Trace("TestToneService#4", ex); }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch (Exception ex) { AppLog.Trace("TestToneService#5", ex); }
                if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
                if (mixPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixPtr);
                Interlocked.Exchange(ref _isPlaying, 0);
            }
        })
        {
            IsBackground = true,
            Name = "AudioRouteMap TestTone"
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();

        return (true, $"Playing {freqHz:0} Hz {mode} test tone ({durationMs / 1000.0:0.0}s)...");
    }
}
