package net.familyphotosync.app

import kotlinx.serialization.json.Json
import net.familyphotosync.app.data.LocalPolicy
import net.familyphotosync.app.data.ScanScope
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class LocalPolicyTest {

    private val now = 1_800_000_000_000L
    private val day = 24L * 60 * 60 * 1000

    private fun daysAgo(days: Int) = now - days * day

    @Test
    fun defaults_match_the_documented_phone_policy() {
        val policy = LocalPolicy()

        assertEquals("keep", policy.skipPrefix)
        assertEquals(60, policy.keepDays)
        assertEquals(-1, policy.ignoreOlderThanDays)
        assertEquals(ScanScope.CAMERA_ROLL, policy.scanScope)
    }

    @Test
    fun policy_survives_a_json_round_trip_and_missing_fields_use_defaults() {
        val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
        val policy = LocalPolicy(
            skipPrefix = "archived",
            keepDays = 30,
            ignoreOlderThanDays = 365,
            scanScope = ScanScope.ALL_MEDIA,
        )

        val raw = json.encodeToString(LocalPolicy.serializer(), policy)
        val restored = json.decodeFromString(LocalPolicy.serializer(), raw)

        assertEquals(policy, restored)
        assertEquals(LocalPolicy(), json.decodeFromString(LocalPolicy.serializer(), "{}"))
        // Policies written by older builds have no scanScope and fall back to the camera roll.
        assertEquals(
            ScanScope.CAMERA_ROLL,
            json.decodeFromString(LocalPolicy.serializer(), """{"skipPrefix":"keep","keepDays":60,"ignoreOlderThanDays":-1}""").scanScope,
        )
    }

    @Test
    fun files_starting_with_the_prefix_are_never_deleted() {
        val policy = LocalPolicy(skipPrefix = "keep")

        assertTrue(policy.isKeptOnDevice("keep_this.jpg"))
        assertTrue(policy.isKeptOnDevice("KEEP_THIS.mp4"))
        assertFalse(policy.isKeptOnDevice("IMG_0001.jpg"))
        assertFalse(policy.canDeleteFromDevice("keep_this.jpg", daysAgo(1000), now, requiredDays = 0))
    }

    @Test
    fun an_empty_prefix_disables_the_protection() {
        val policy = LocalPolicy(skipPrefix = "  ")

        assertFalse(policy.isKeptOnDevice("keep_this.jpg"))
        assertTrue(policy.canDeleteFromDevice("keep_this.jpg", daysAgo(90), now, requiredDays = 14))
    }

    @Test
    fun the_phone_keep_window_is_a_floor_on_top_of_the_server_retention() {
        val policy = LocalPolicy(keepDays = 60)

        // The reminder needs both: server retention (7) floored by the phone keep window (60).
        assertFalse(policy.canDeleteFromDevice("IMG_1.jpg", daysAgo(30), now, requiredDays = policy.autoCleanupAfterDays(7)))
        assertTrue(policy.canDeleteFromDevice("IMG_1.jpg", daysAgo(61), now, requiredDays = policy.autoCleanupAfterDays(7)))
        assertEquals(60, policy.autoCleanupAfterDays(7))
        assertEquals(90, policy.autoCleanupAfterDays(90))
    }

    @Test
    fun the_keep_window_still_applies_when_server_retention_is_disabled() {
        val policy = LocalPolicy(keepDays = 60)

        assertFalse(policy.canDeleteFromDevice("IMG_1.jpg", daysAgo(30), now, requiredDays = policy.keepDays))
        assertTrue(policy.canDeleteFromDevice("IMG_1.jpg", daysAgo(90), now, requiredDays = policy.keepDays))
        assertEquals(60, policy.autoCleanupAfterDays(0))
    }

    @Test
    fun disabling_both_windows_keeps_the_legacy_delete_everything_behaviour() {
        val policy = LocalPolicy(keepDays = 0)

        assertTrue(policy.canDeleteFromDevice("IMG_1.jpg", daysAgo(1), now, requiredDays = policy.keepDays))
    }

    @Test
    fun the_age_cutoff_hides_old_media_from_the_scan() {
        val disabled = LocalPolicy(ignoreOlderThanDays = -1)
        val year = LocalPolicy(ignoreOlderThanDays = 365)

        assertTrue(disabled.shouldScan(daysAgo(5000), now))
        assertTrue(year.shouldScan(daysAgo(10), now))
        assertTrue(year.shouldScan(daysAgo(365), now))
        assertFalse(year.shouldScan(daysAgo(400), now))
    }

    @Test
    fun normalization_repairs_values_typed_into_the_settings_fields() {
        assertEquals(
            LocalPolicy(skipPrefix = "keep", keepDays = 0, ignoreOlderThanDays = -1),
            LocalPolicy(skipPrefix = "  keep  ", keepDays = -5, ignoreOlderThanDays = -99).normalized(),
        )
        assertEquals(
            LocalPolicy(keepDays = 60, ignoreOlderThanDays = 1),
            LocalPolicy(keepDays = 60, ignoreOlderThanDays = 0).normalized(),
        )
    }
}
