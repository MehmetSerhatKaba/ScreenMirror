package com.serhat.screenmirror

import androidx.media3.common.C
import androidx.media3.datasource.BaseDataSource
import androidx.media3.datasource.DataSpec
import androidx.media3.common.util.UnstableApi
import java.io.InputStream
import java.net.Socket

/**
 * PC'nin TCP soketine bağlanıp MPEG-TS byte akışını doğrudan ExoPlayer'a besleyen
 * canlı, sonu olmayan bir DataSource. ExoPlayer bunu normal bir "dosya" gibi okur,
 * ama aslında PC'den canlı akan bir soket.
 */
@UnstableApi
class TcpStreamDataSource(
    private val host: String,
    private val port: Int
) : BaseDataSource(/* isNetwork= */ true) {

    private var socket: Socket? = null
    private var inputStream: InputStream? = null

    override fun open(dataSpec: DataSpec): Long {
        socket = Socket(host, port).apply {
            tcpNoDelay = true // Nagle algoritmasını kapat, gecikmeyi azalt
            receiveBufferSize = 1 shl 20 // 1 MB — ani ağ dalgalanmalarında buffer taşmasını önler
        }
        inputStream = socket!!.getInputStream()
        transferInitializing(dataSpec)
        transferStarted(dataSpec)
        // Canlı akış: toplam uzunluk bilinmiyor (C.LENGTH_UNSET), ExoPlayer'a "bu sonsuz bir akış" der.
        return C.LENGTH_UNSET.toLong()
    }

    override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
        val stream = inputStream ?: return C.RESULT_END_OF_INPUT
        val bytesRead = stream.read(buffer, offset, length)
        if (bytesRead == -1) return C.RESULT_END_OF_INPUT
        bytesTransferred(bytesRead)
        return bytesRead
    }

    override fun getUri() = null

    override fun close() {
        try {
            inputStream?.close()
            socket?.close()
        } finally {
            inputStream = null
            socket = null
            transferEnded()
        }
    }
}
