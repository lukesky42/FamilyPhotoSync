package net.familyphotosync.app.net

import android.content.ContentResolver
import android.net.Uri
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import net.familyphotosync.app.data.PolicyResponse
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.UploadResponse
import net.familyphotosync.app.data.VerifyResponse
import okhttp3.MediaType
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okio.BufferedSink
import java.io.IOException
import java.security.MessageDigest
import java.time.format.DateTimeFormatter
import java.util.concurrent.TimeUnit

class ApiException(message: String, val statusCode: Int = 0) : IOException(message)

/**
 * Streaming client for the FamilyPhotoSync server (spec §2.2, §3.3).
 *
 * Uploads are streamed straight from the [ContentResolver] into the socket — a 4K video never
 * lands in RAM. The SHA-256 is computed first and sent as `X-Sha256` so the server can verify the
 * received bytes and answer `422 Unprocessable Entity` on any corruption.
 */
class SyncApiClient(
    private val client: OkHttpClient = defaultClient(),
    private val json: Json = Json { ignoreUnknownKeys = true },
) {

    suspend fun fetchPolicy(config: ServerConfig): PolicyResponse = withContext(Dispatchers.IO) {
        val request = requestBuilder(config, "/api/sync/policy").get().build()
        execute(request) { body -> json.decodeFromString<PolicyResponse>(body) }
    }

    suspend fun heartbeat(config: ServerConfig): Unit = withContext(Dispatchers.IO) {
        val request = requestBuilder(config, "/api/sync/heartbeat").post(EMPTY_BODY).build()
        execute(request) { }
    }

    suspend fun verifyRemote(config: ServerConfig, sha256: String): VerifyResponse = withContext(Dispatchers.IO) {
        val request = requestBuilder(config, "/api/sync/verify?sha256=$sha256").get().build()
        execute(request) { body -> json.decodeFromString<VerifyResponse>(body) }
    }

    /**
     * Streams [uri] to the server. [onProgress] receives the number of bytes written so far.
     * Returns the parsed upload response; the SHA-256 mismatch case surfaces as a 422 [ApiException].
     */
    suspend fun upload(
        config: ServerConfig,
        resolver: ContentResolver,
        uri: Uri,
        fileName: String,
        sizeBytes: Long,
        capturedAtLocal: String,
        sha256: String,
        onProgress: (Long) -> Unit = {},
    ): UploadResponse = withContext(Dispatchers.IO) {
        val body = ContentUriRequestBody(resolver, uri, sizeBytes, onProgress)
        val request = requestBuilder(config, "/api/sync/upload")
            .header("X-File-Name", Uri.encode(fileName))
            .header("X-Sha256", sha256)
            .header("X-Captured-Utc", capturedAtLocal)
            .post(body)
            .build()

        execute(request) { responseBody -> json.decodeFromString<UploadResponse>(responseBody) }
    }

    /** Streaming SHA-256 of the original bytes; blocks on disk I/O only. */
    suspend fun computeSha256(resolver: ContentResolver, uri: Uri): String = withContext(Dispatchers.IO) {
        val digest = MessageDigest.getInstance("SHA-256")
        resolver.openInputStream(uri)?.use { input ->
            val buffer = ByteArray(256 * 1024)
            while (true) {
                val read = input.read(buffer)
                if (read <= 0) break
                digest.update(buffer, 0, read)
            }
        } ?: throw IOException("Cannot open $uri")

        digest.digest().joinToString("") { "%02x".format(it) }
    }

    private inline fun <T> execute(request: Request, parse: (String) -> T): T {
        client.newCall(request).execute().use { response ->
            val text = response.body?.string().orEmpty()

            if (!response.isSuccessful) {
                throw ApiException(
                    "HTTP ${response.code} ${response.message}: ${text.take(300)}",
                    response.code,
                )
            }

            return parse(text)
        }
    }

    private fun requestBuilder(config: ServerConfig, path: String): Request.Builder =
        Request.Builder()
            .url(config.serverUrl.trimEnd('/') + path)
            .header("X-Device-Token", config.token)
            .header("Accept", "application/json")

    private class ContentUriRequestBody(
        private val resolver: ContentResolver,
        private val uri: Uri,
        private val sizeBytes: Long,
        private val onProgress: (Long) -> Unit,
    ) : RequestBody() {

        override fun contentType(): MediaType? = null

        override fun contentLength(): Long = sizeBytes

        override fun writeTo(sink: BufferedSink) {
            val input = resolver.openInputStream(uri) ?: throw IOException("Cannot open $uri")

            input.use {
                val buffer = ByteArray(BUFFER_SIZE)
                var written = 0L

                while (true) {
                    val read = it.read(buffer)
                    if (read <= 0) break
                    sink.write(buffer, 0, read)
                    written += read
                    onProgress(written)
                }

                sink.flush()
            }
        }

        companion object {
            private const val BUFFER_SIZE = 128 * 1024
        }
    }

    companion object {
        val CapturedAtFormat: DateTimeFormatter = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss")

        private val EMPTY_BODY = ByteArray(0).toRequestBody("application/octet-stream".toMediaType())

        /**
         * Long write timeout: multi-gigabyte videos over Wi-Fi. No call timeout so a slow but
         * healthy transfer is never aborted mid-file.
         */
        fun defaultClient(): OkHttpClient = OkHttpClient.Builder()
            .connectTimeout(30, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .writeTimeout(30, TimeUnit.MINUTES)
            .callTimeout(0, TimeUnit.MILLISECONDS)
            .retryOnConnectionFailure(true)
            .build()
    }
}
