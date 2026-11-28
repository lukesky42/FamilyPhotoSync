package net.familyphotosync.app.ui

import androidx.camera.core.CameraSelector
import androidx.camera.core.ExperimentalGetImage
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * CameraX preview with ZXing decoding of the QR onboarding payload (spec §2.2).
 * Decoding runs on a single background executor and stops at the first successful read.
 */
@Composable
fun QrScannerView(
    onDecoded: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val handled = remember { AtomicBoolean(false) }
    val mainExecutor = remember(context) { ContextCompat.getMainExecutor(context) }
    val analysisExecutor = remember { Executors.newSingleThreadExecutor() }
    val previewView = remember {
        PreviewView(context).apply { scaleType = PreviewView.ScaleType.FILL_CENTER }
    }

    DisposableEffect(lifecycleOwner) {
        val providerFuture = ProcessCameraProvider.getInstance(context)

        providerFuture.addListener(
            {
                val provider = runCatching { providerFuture.get() }.getOrNull() ?: return@addListener

                val preview = Preview.Builder().build().apply {
                    surfaceProvider = previewView.surfaceProvider
                }

                val analysis = ImageAnalysis.Builder()
                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                    .build()
                    .apply {
                        setAnalyzer(analysisExecutor) { proxy ->
                            try {
                                if (!handled.get()) {
                                    val text = QrDecoder.decode(proxy)
                                    if (text != null && handled.compareAndSet(false, true)) {
                                        mainExecutor.execute { onDecoded(text) }
                                    }
                                }
                            } finally {
                                proxy.close()
                            }
                        }
                    }

                runCatching {
                    provider.unbindAll()
                    provider.bindToLifecycle(
                        lifecycleOwner,
                        CameraSelector.DEFAULT_BACK_CAMERA,
                        preview,
                        analysis,
                    )
                }
            },
            mainExecutor,
        )

        onDispose {
            runCatching { analysisExecutor.shutdown() }
            runCatching { ProcessCameraProvider.getInstance(context).get().unbindAll() }
        }
    }

    AndroidView(factory = { previewView }, modifier = modifier)
}

internal object QrDecoder {

    @androidx.annotation.OptIn(ExperimentalGetImage::class)
    fun decode(proxy: ImageProxy): String? {
        val image = proxy.image ?: return null
        val width = proxy.width
        val height = proxy.height
        if (width <= 0 || height <= 0) return null

        val plane = image.planes.firstOrNull() ?: return null
        val buffer = plane.buffer
        val rowStride = plane.rowStride
        val pixelStride = plane.pixelStride

        val gray = ByteArray(width * height)
        val row = ByteArray(rowStride)
        buffer.rewind()

        var offset = 0
        for (y in 0 until height) {
            val toRead = minOf(rowStride, buffer.remaining())
            if (toRead <= 0) break
            buffer.get(row, 0, toRead)

            var x = 0
            while (x < width) {
                gray[offset + x] = row[x * pixelStride]
                x++
            }

            offset += width
        }

        val (data, dataWidth, dataHeight) = when (proxy.imageInfo.rotationDegrees) {
            90 -> rotate(gray, width, height, 90)
            180 -> rotate(gray, width, height, 180)
            270 -> rotate(gray, width, height, 270)
            else -> Triple(gray, width, height)
        }

        return runCatching {
            val source = PlanarYUVLuminanceSource(data, dataWidth, dataHeight, 0, 0, dataWidth, dataHeight, false)
            val bitmap = BinaryBitmap(HybridBinarizer(source))
            reader().decodeWithState(bitmap).text
        }.getOrNull()
    }

    private fun reader() = MultiFormatReader().apply {
        setHints(
            mapOf(
                DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
                DecodeHintType.TRY_HARDER to true,
                DecodeHintType.CHARACTER_SET to "UTF-8",
            ),
        )
    }

    private fun rotate(source: ByteArray, width: Int, height: Int, degrees: Int): Triple<ByteArray, Int, Int> {
        val out = ByteArray(width * height)

        when (degrees) {
            90 -> {
                for (y in 0 until height) {
                    for (x in 0 until width) {
                        out[x * height + (height - 1 - y)] = source[y * width + x]
                    }
                }

                return Triple(out, height, width)
            }

            180 -> {
                for (y in 0 until height) {
                    for (x in 0 until width) {
                        out[(height - 1 - y) * width + (width - 1 - x)] = source[y * width + x]
                    }
                }

                return Triple(out, width, height)
            }

            else -> {
                for (y in 0 until height) {
                    for (x in 0 until width) {
                        out[(width - 1 - x) * height + y] = source[y * width + x]
                    }
                }

                return Triple(out, height, width)
            }
        }
    }
}
