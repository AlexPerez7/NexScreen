using System.Threading.Channels;
using NexScreen.Core.Protocol;

namespace NexScreen.Core.Audio;

/// <summary>
/// Envía a la tablet el audio capturado del PC. Entre la captura y la red hay una cola corta: si la
/// red se atrasa se descarta lo más viejo, porque el audio atrasado es peor que un salto.
/// </summary>
internal sealed class AudioStreamer
{
    /// <summary>~320 ms de audio (los trozos son de ~10 ms).</summary>
    private const int QueueCapacity = 32;

    private readonly MessageChannel _channel;

    public AudioStreamer(MessageChannel channel) => _channel = channel;

    /// <summary>Corre hasta que se cancele o falle; un error de audio nunca se propaga a la sesión.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var queue = Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

        var capture = new WasapiLoopback().RunAsync(queue.Writer, ct);
        try
        {
            await foreach (var chunk in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await _channel.WriteAudioAsync(chunk.PtsUs, chunk.Pcm, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            // La conexión se cayó: el bucle de recepción de la sesión lo informa.
        }
        catch (Exception ex)
        {
            Log.Warn($"El audio se detuvo: {ex.Message}");
        }
        finally
        {
            await capture.ConfigureAwait(false);
        }
    }
}
