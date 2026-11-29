package net.familyphotosync.app.net

import android.content.ContentResolver
import android.net.Uri
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import net.familyphotosync.app.data.PolicyResponse
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.SyncReportRequest
import net.familyphotosync.app.data.SyncSettingsRequest
import net.familyphotosync.app.data.SyncSettingsResponse
import net.familyphotosync.app.data.UploadResponse
import net.familyphotosync.app.data.VerifyResponse
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okio.BufferedSink
import java.io.IOException
import java.security.MessageDigest
import java.time.format.DateTimeFormatter
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resumeWithException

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

    /** Tells the server a pass finished so it can email the sync report. */
    suspend fun reportSync(config: ServerConfig, report: SyncReportRequest): Unit = withContext(Dispatchers.IO) {
        val body = json
            .encodeToString(SyncReportRequest.serializer(), report)
            .toRequestBody(JSON_MEDIA_TYPE)
        val request = requestBuilder(config, "/api/sync/report").post(body).build()
        execute(request) { }
    }

    /** Changes the device's full NAS target path; `null` (or blank) resets to the server's share. */
    suspend fun updateTargetNasRoot(config: ServerConfig, targetNasRoot: String?): SyncSettingsResponse =
        withContext(Dispatchers.IO) {
            val body = json
                .encodeToString(SyncSettingsRequest.serializer(), SyncSettingsRequest(targetNasRoot))
                .toRequestBody(JSON_MEDIA_TYPE)
            val request = requestBuilder(config, "/api/sync/settings").post(body).build()
            execute(request) { responseBody -> json.decodeFromString<SyncSettingsResponse>(responseBody) }
        }

    /**
     * Streams [uri] to the server. [onProgress] receives the number of bytes written so far.
     * Returns the parsed upload response; the SHA-256 mismatch case surfaces as a 422 [ApiException].
     *
     * The declared `Content-Length` is the **measured** provider length, not the cached MediaStore
     * size: screenshots that were edited or re-saved often report a stale `SIZE`, and a wrong
     * `Content-Length` makes OkHttp abort with *expected N bytes but received M*. When the length
     * turns out to be wrong anyway (a provider that streams more than it reports), the upload is
     * retried once as a chunked body, which carries no length at all.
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
        val measured = exactLength(resolver, uri)
        val declared = measured ?: sizeBytes

        try {
            postUpload(config, resolver, uri, fileName, capturedAtLocal, sha256, declared, onProgress)
        } catch (ex: IOException) {
            if (!TransferErrors.isSizeMismatch(ex)) throw ex

            postUpload(config, resolver, uri, fileName, capturedAtLocal, sha256, UNKNOWN_LENGTH, onProgress)
        }
    }

    private suspend fun postUpload(
        config: ServerConfig,
        resolver: ContentResolver,
        uri: Uri,
        fileName: String,
        capturedAtLocal: String,
        sha256: String,
        declaredLength: Long,
        onProgress: (Long) -> Unit,
    ): UploadResponse = withContext(Dispatchers.IO) {
        val body = ContentUriRequestBody(resolver, uri, declaredLength, onProgress)
        val request = requestBuilder(config, "/api/sync/upload")
            .header("X-File-Name", Uri.encode(fileName))
            .header("X-Sha256", sha256)
            .header("X-Captured-Utc", capturedAtLocal)
            .post(body)
            .build()

        execute(request) { responseBody -> json.decodeFromString<UploadResponse>(responseBody) }
    }

    /** Authoritative byte count of [uri] from the provider, or `null` when it cannot be measured. */
    private fun exactLength(resolver: ContentResolver, uri: Uri): Long? = runCatching {
        resolver.openAssetFileDescriptor(uri, "r")?.use { it.length }
    }.getOrNull()?.takeIf { it > 0 }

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

    private suspend fun <T> execute(request: Request, parse: (String) -> T): T =
        suspendCancellableCoroutine { continuation ->
            val call = client.newCall(request)
            continuation.invokeOnCancellation { call.cancel() }

            // A stop that landed before the request went out must not still put bytes on the wire.
            if (!continuation.isActive) return@suspendCancellableCoroutine

            call.enqueue(
                object : Callback {
                    override fun onFailure(call: Call, e: IOException) {
                        continuation.resumeWithException(e)
                    }

                    override fun onResponse(call: Call, response: Response) {
                        response.use {
                            continuation.resumeWith(
                                runCatching {
                                    val text = response.body?.string().orEmpty()

                                    if (!response.isSuccessful) {
                                        throw ApiException(
                                            "HTTP ${response.code} ${response.message}: ${text.take(300)}",
                                            response.code,
                                        )
                                    }

                                    parse(text)
                                },
                            )
                        }
                    }
                },
            )
        }

    private fun requestBuilder(config: ServerConfig, path: String): Request.Builder =
        Request.Builder()
            .url(config.serverUrl.trimEnd('/') + path)
            .header("X-Device-Token", config.token)
            .header("Accept", "application/json")

    private class ContentUriRequestBody(
        private val resolver: ContentResolver,
        private val uri: Uri,
        private val declaredLength: Long,
        private val onProgress: (Long) -> Unit,
    ) : RequestBody() {

        override fun contentType(): MediaType? = null

        /** `-1` makes OkHttp frame the body as `Transfer-Encoding: chunked`. */
        override fun contentLength(): Long = declaredLength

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

        /** OkHttp sends a chunked body when the request body reports an unknown length. */
        private const val UNKNOWN_LENGTH = -1L

        private val EMPTY_BODY = ByteArray(0).toRequestBody("application/octet-stream".toMediaType())

        private val JSON_MEDIA_TYPE = "application/json; charset=utf-8".toMediaType()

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
