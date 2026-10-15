using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace NexScreen.Core.Audio;

/// <summary>Un trozo de audio capturado: PCM de 16 bits intercalado y su marca de tiempo en microsegundos.</summary>
internal readonly record struct AudioChunk(long PtsUs, byte[] Pcm);

/// <summary>
/// Captura lo que suena en el dispositivo de salida predeterminado de Windows (WASAPI loopback) y lo
/// entrega como PCM de 16 bits, 48 kHz, estéreo. Windows convierte el formato (AUTOCONVERTPCM), así
/// que no hace falta remuestrear. Si el dispositivo predeterminado cambia (por ejemplo, al enchufar
/// auriculares), reabre la captura sobre el nuevo.
/// </summary>
internal sealed class WasapiLoopback
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * 2;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>Captura hasta que se cancele; los trozos van a <paramref name="output"/>.</summary>
    public Task RunAsync(ChannelWriter<AudioChunk> output, CancellationToken ct) =>
        // Hilo propio: el sondeo es continuo y no debe competir con el pool.
        Task.Factory.StartNew(() => CaptureLoop(output, ct), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void CaptureLoop(ChannelWriter<AudioChunk> output, CancellationToken ct)
    {
        // Sin esto, Sleep(5) duerme hasta ~15 ms y el audio sale a saltos.
        NativeTime.timeBeginPeriod(1);
        var clock = Stopwatch.StartNew();
        try
        {
            var warned = false;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    CaptureOnce(output, clock, ct);
                    warned = false;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                    // Dispositivo invalidado o sin dispositivo de salida: reintentar sin llenar el log.
                    if (!warned) Log.Warn($"Captura de audio interrumpida, se reintenta: {ex.Message}");
                    warned = true;
                }

                if (ct.WaitHandle.WaitOne(RetryDelay)) break;
            }
        }
        finally
        {
            NativeTime.timeEndPeriod(1);
            output.TryComplete();
        }
    }

    private static void CaptureOnce(ChannelWriter<AudioChunk> output, Stopwatch clock, CancellationToken ct)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        var format = IntPtr.Zero;
        try
        {
            device = enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia);
            var iid = typeof(IAudioClient).GUID;
            client = (IAudioClient)device.Activate(ref iid, ClsCtxAll, IntPtr.Zero);

            var wave = new WaveFormatEx
            {
                FormatTag = 1, // PCM
                Channels = Channels,
                SamplesPerSec = SampleRate,
                AvgBytesPerSec = SampleRate * BytesPerFrame,
                BlockAlign = BytesPerFrame,
                BitsPerSample = 16,
            };
            format = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
            Marshal.StructureToPtr(wave, format, false);

            // Búfer de 100 ms (en unidades de 100 ns): sobra para sondear cada 5 ms.
            client.Initialize(ShareModeShared, StreamLoopback | StreamAutoConvertPcm | StreamSrcDefaultQuality,
                1_000_000, 0, format, IntPtr.Zero);
            var captureIid = typeof(IAudioCaptureClient).GUID;
            capture = (IAudioCaptureClient)client.GetService(ref captureIid);

            client.Start();
            Log.Info("Captura de audio del PC iniciada");
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    DrainPackets(capture, output, clock);
                    if (ct.WaitHandle.WaitOne(PollInterval)) return;
                }
            }
            finally
            {
                client.Stop();
            }
        }
        finally
        {
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            if (capture is not null) Marshal.ReleaseComObject(capture);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void DrainPackets(IAudioCaptureClient capture, ChannelWriter<AudioChunk> output, Stopwatch clock)
    {
        while (capture.GetNextPacketSize() > 0)
        {
            capture.GetBuffer(out var data, out var count, out var flags, out _, out _);
            try
            {
                var pcm = new byte[count * BytesPerFrame];
                // Silencio: Windows no garantiza que el búfer tenga ceros, hay que ignorarlo.
                if ((flags & BufferSilent) == 0) Marshal.Copy(data, pcm, 0, pcm.Length);
                // El tiempo se toma al leer, menos lo que dura el trozo: aproxima el inicio de la muestra.
                var ptsUs = clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency - count * 1_000_000L / SampleRate;
                output.TryWrite(new AudioChunk(ptsUs, pcm));
            }
            finally
            {
                capture.ReleaseBuffer(count);
            }
        }
    }

    // ---- Interop COM ----

    private const int DataFlowRender = 0;
    private const int RoleMultimedia = 1;
    private const int ClsCtxAll = 0x17;
    private const int ShareModeShared = 0;
    private const int StreamLoopback = 0x00020000;
    private const int StreamAutoConvertPcm = unchecked((int)0x80000000);
    private const int StreamSrcDefaultQuality = 0x08000000;
    private const int BufferSilent = 0x2;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        IMMDevice GetDefaultAudioEndpoint(int dataFlow, int role);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object Activate(ref Guid iid, int clsCtx, IntPtr activationParams);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        uint GetBufferSize();
        long GetStreamLatency();
        uint GetCurrentPadding();
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr eventHandle);
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetService(ref Guid iid);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out int flags, out long devicePosition, out long qpcPosition);
        void ReleaseBuffer(uint frames);
        uint GetNextPacketSize();
    }

    private static class NativeTime
    {
        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint period);
    }
}
