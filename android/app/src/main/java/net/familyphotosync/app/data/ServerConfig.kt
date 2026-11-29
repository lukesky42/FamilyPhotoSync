package net.familyphotosync.app.data

import kotlinx.serialization.Serializable

/**
 * Payload produced by the server's onboarding QR code
 * (`Devices -> Enrol device -> Show QR`). See `FamilyPhotoSync.Core.Services.AndroidDeviceService.BuildQrPayload`.
 */
@Serializable
data class OnboardingPayload(
    val v: Int = 1,
    val name: String,
    val url: String,
    val token: String,
    val retentionDays: Int? = null,
    val targetNasRoot: String? = null,
    val targetSubfolder: String? = null,
)

@Serializable
enum class ScheduleFrequency {
    Daily,
    Weekly
}

/** Automatic-backup schedule defined on the server per device. */
@Serializable
data class DeviceSchedule(
    val enabled: Boolean = false,
    val frequency: ScheduleFrequency = ScheduleFrequency.Daily,
    val hour: Int = 2,
    val minute: Int = 0,
    /** 0 = Sunday … 6 = Saturday; used for weekly schedules. */
    val dayOfWeek: Int = 0,
)

@Serializable
data class ServerConfig(
    val deviceName: String,
    val serverUrl: String,
    val token: String,
    val retentionDays: Int,
    /** Local switch on this phone; automatic runs also need the server schedule to be enabled. */
    val automaticSyncEnabled: Boolean = false,
    val schedule: DeviceSchedule = DeviceSchedule(),
    /** Full NAS root configured for this device; `null` = the server's configured share. */
    val targetNasRoot: String? = null,
    /** Resolved full path reported by the server, for display only. */
    val targetNasRootEffective: String? = null,
    /** Folder under `{yyyy}/{MM}` used by this device, for display only. */
    val targetSubfolder: String? = null,
)

/** Response of `GET /api/sync/policy`. */
@Serializable
data class PolicyResponse(
    val deviceName: String,
    val retentionDays: Int,
    val maxUploadBytes: Long,
    val requireSha256: Boolean,
    val allowedExtensions: List<String> = emptyList(),
    val schedule: DeviceSchedule = DeviceSchedule(),
    val targetNasRoot: String? = null,
    val targetNasRootEffective: String? = null,
    val targetSubfolder: String? = null,
)

/** Body of `POST /api/sync/settings`; blank/null resets the device to the server's share. */
@Serializable
data class SyncSettingsRequest(
    val targetNasRoot: String? = null,
)

/** Response of `POST /api/sync/settings`. */
@Serializable
data class SyncSettingsResponse(
    val status: String,
    val targetNasRoot: String? = null,
    val targetNasRootEffective: String? = null,
    val targetSubfolder: String? = null,
)

/** Response of `GET /api/sync/verify`. */
@Serializable
data class VerifyResponse(
    val exists: Boolean,
    val relativePath: String? = null,
    val sizeBytes: Long? = null,
)

/** Response body of `POST /api/sync/upload`. */
@Serializable
data class UploadResponse(
    val status: String,
    val message: String? = null,
    val sha256: String? = null,
    val sizeBytes: Long = 0,
    val relativePath: String? = null,
    val storedFileName: String? = null,
    val capturedAtLocal: String? = null,
    val renamedForCollision: Boolean = false,
)

/** Body of `POST /api/sync/report`: the counters of one finished backup pass. */
@Serializable
data class SyncReportRequest(
    val scanned: Int,
    val uploaded: Int,
    val duplicated: Int,
    val failed: Int,
    val message: String? = null,
)
