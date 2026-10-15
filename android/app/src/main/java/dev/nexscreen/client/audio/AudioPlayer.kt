package dev.nexscreen.client.audio

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.util.Log

/**
 * Reproduce el audio PCM de 16 bits que manda el PC. Escribe sin bloquear: el hilo de red también
 * recibe el video, así que si el búfer está lleno se descarta lo que no entra (mejor un salto que
 * acumular retraso).
 */
class AudioPlayer(sampleRate: Int, channels: Int) {
    private val track: AudioTrack

    init {
        val channelMask = if (channels == 1) AudioFormat.CHANNEL_OUT_MONO else AudioFormat.CHANNEL_OUT_STEREO
        val format = AudioFormat.Builder()
            .setSampleRate(sampleRate)
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
            .setChannelMask(channelMask)
            .build()
        val bytesPerSecond = sampleRate * channels * 2
        val minBuffer = AudioTrack.getMinBufferSize(sampleRate, channelMask, AudioFormat.ENCODING_PCM_16BIT)
        // ~120 ms: aguanta los tirones de la red sin sumar un retraso notable.
        val bufferSize = maxOf(minBuffer, bytesPerSecond * BUFFER_MS / 1000)
        track = AudioTrack.Builder()
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE)
                    .build(),
            )
            .setAudioFormat(format)
            .setBufferSizeInBytes(bufferSize)
            .setTransferMode(AudioTrack.MODE_STREAM)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .build()
        track.play()
    }

    /** Encola las muestras PCM de [data] desde [offset]; lo que no entra en el búfer se descarta. */
    fun write(data: ByteArray, offset: Int, size: Int) {
        val written = track.write(data, offset, size, AudioTrack.WRITE_NON_BLOCKING)
        if (written < 0) Log.w(TAG, "AudioTrack.write falló: $written")
    }

    fun release() {
        try {
            track.stop()
        } catch (e: IllegalStateException) {
            // Ya detenido.
        }
        track.release()
    }

    private companion object {
        const val TAG = "AudioPlayer"
        const val BUFFER_MS = 120
    }
}
