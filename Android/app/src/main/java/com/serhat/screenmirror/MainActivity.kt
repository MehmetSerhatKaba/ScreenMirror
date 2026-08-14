package com.serhat.screenmirror

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.annotation.OptIn
import androidx.media3.common.MediaItem
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.MediaSource
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.common.MimeTypes
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import com.serhat.screenmirror.databinding.ActivityMainBinding

/**
 * Uygulama açılışında otomatik olarak ağdaki PC'yi arar (PcDiscovery),
 * bulduğunda TCP soketine bağlanıp (TcpStreamDataSource) ExoPlayer ile
 * MPEG-TS akışını doğrudan ekrana basar.
 */
@OptIn(UnstableApi::class)
class MainActivity : ComponentActivity() {

    private lateinit var binding: ActivityMainBinding
    private var player: ExoPlayer? = null
    private val discovery = PcDiscovery()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.retryButton.setOnClickListener {
            startDiscoveryAndConnect()
        }

        startDiscoveryAndConnect()
    }

    private fun startDiscoveryAndConnect() {
        showSearchingUi()

        CoroutineScope(Dispatchers.Main).launch {
            val pcs = discovery.discoverPcs()

            if (pcs.isEmpty()) {
                showNoPcFoundUi()
                return@launch
            }

            // Basitlik için ilk bulunan PC'ye otomatik bağlan.
            // Birden fazla PC senaryosu için burada bir seçim ekranı eklenebilir.
            val target = pcs.first()
            binding.statusText.text = getString(R.string.connecting_to, target.name)

            connectAndPlay(target)
        }
    }

    private fun connectAndPlay(pc: DiscoveredPc) {
        val dataSourceFactory = DataSource.Factory {
            TcpStreamDataSource(pc.ipAddress, pc.streamPort)
        }

        val mediaItem = MediaItem.Builder()
            .setUri("tcp://${pc.ipAddress}:${pc.streamPort}") // Sembolik URI, gerçek okuma TcpStreamDataSource'ta
            .setMimeType(MimeTypes.APPLICATION_MP4) // MPEG-TS için ExoPlayer'ın uygun extractor'ı otomatik seçilir
            .build()

        val mediaSource: MediaSource = ProgressiveMediaSource.Factory(dataSourceFactory)
            .createMediaSource(mediaItem)

        player = ExoPlayer.Builder(this)
            .build()
            .also { exoPlayer ->
                binding.playerView.player = exoPlayer
                exoPlayer.setMediaSource(mediaSource)
                exoPlayer.prepare()
                exoPlayer.playWhenReady = true
            }

        showPlayerUi()
    }

    private fun showSearchingUi() {
        binding.statusContainer.visibility = android.view.View.VISIBLE
        binding.playerView.visibility = android.view.View.GONE
        binding.searchProgress.visibility = android.view.View.VISIBLE
        binding.retryButton.visibility = android.view.View.GONE
        binding.statusText.text = getString(R.string.searching_for_pc)
    }

    private fun showNoPcFoundUi() {
        binding.searchProgress.visibility = android.view.View.GONE
        binding.retryButton.visibility = android.view.View.VISIBLE
        binding.statusText.text = getString(R.string.no_pc_found)
    }

    private fun showPlayerUi() {
        binding.statusContainer.visibility = android.view.View.GONE
        binding.playerView.visibility = android.view.View.VISIBLE
    }

    override fun onDestroy() {
        player?.release()
        player = null
        super.onDestroy()
    }
}
