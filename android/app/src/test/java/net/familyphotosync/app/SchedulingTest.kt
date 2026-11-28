package net.familyphotosync.app

import net.familyphotosync.app.data.DeviceSchedule
import net.familyphotosync.app.data.ScheduleFrequency
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.media.MediaIdentity
import net.familyphotosync.app.work.SchedulePlanner
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Duration
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId

class SchedulePlannerTest {

    private val now = LocalDateTime.of(2026, 11, 28, 10, 30) // Saturday

    @Test
    fun daily_schedule_runs_today_when_the_time_is_still_ahead() {
        val schedule = DeviceSchedule(enabled = true, frequency = ScheduleFrequency.Daily, hour = 18, minute = 15)

        val delay = Duration.ofMillis(SchedulePlanner.nextRunDelayMillis(schedule, now))

        assertEquals(Duration.ofHours(7).plusMinutes(45), delay)
    }

    @Test
    fun daily_schedule_rolls_to_tomorrow_when_the_time_has_passed() {
        val schedule = DeviceSchedule(enabled = true, frequency = ScheduleFrequency.Daily, hour = 2, minute = 0)

        val delay = Duration.ofMillis(SchedulePlanner.nextRunDelayMillis(schedule, now))

        assertEquals(Duration.ofHours(15).plusMinutes(30), delay)
    }

    @Test
    fun weekly_schedule_honours_the_day_of_week() {
        // 0 = Sunday … 6 = Saturday; Monday at 03:00 is two days after Saturday.
        val schedule = DeviceSchedule(
            enabled = true,
            frequency = ScheduleFrequency.Weekly,
            hour = 3,
            minute = 0,
            dayOfWeek = 1,
        )

        val delay = Duration.ofMillis(SchedulePlanner.nextRunDelayMillis(schedule, now))

        assertEquals(Duration.ofDays(2).minusHours(7).minusMinutes(30), delay)
    }

    @Test
    fun weekly_schedule_on_the_same_day_uses_the_next_week_once_the_time_passed() {
        val schedule = DeviceSchedule(
            enabled = true,
            frequency = ScheduleFrequency.Weekly,
            hour = 9,
            minute = 0,
            dayOfWeek = 6,
        )

        val delay = Duration.ofMillis(SchedulePlanner.nextRunDelayMillis(schedule, now))

        assertEquals(Duration.ofDays(7).minusHours(1).minusMinutes(30), delay)
    }

    @Test
    fun out_of_range_values_are_clamped_instead_of_throwing() {
        val schedule = DeviceSchedule(enabled = true, hour = 99, minute = 99, dayOfWeek = 42)

        assertTrue(SchedulePlanner.nextRunDelayMillis(schedule, now) > 0)
        assertEquals("Weekly on Saturday at 23:59", SchedulePlanner.describe(schedule.copy(
            frequency = ScheduleFrequency.Weekly,
        )))
    }

    @Test
    fun describe_covers_both_frequencies() {
        assertEquals(
            "Daily at 02:05",
            SchedulePlanner.describe(DeviceSchedule(hour = 2, minute = 5)),
        )
        assertEquals(
            "Weekly on Wednesday at 21:30",
            SchedulePlanner.describe(
                DeviceSchedule(frequency = ScheduleFrequency.Weekly, hour = 21, minute = 30, dayOfWeek = 3),
            ),
        )
    }

    @Test
    fun intervals_match_the_frequency() {
        assertEquals(Duration.ofDays(1).toMillis(), SchedulePlanner.intervalMillis(ScheduleFrequency.Daily))
        assertEquals(Duration.ofDays(7).toMillis(), SchedulePlanner.intervalMillis(ScheduleFrequency.Weekly))
    }
}

class MediaIdentityTest {

    @Test
    fun ledger_key_identifies_the_media_row_and_its_capture_time() {
        assertEquals("42:1700000000000", MediaIdentity.ledgerKey(42, 1_700_000_000_000))
        assertEquals("42:1700000000001", MediaIdentity.ledgerKey(42, 1_700_000_000_001))
        assertEquals("43:1700000000000", MediaIdentity.ledgerKey(43, 1_700_000_000_000))
    }

    @Test
    fun capture_date_is_expressed_in_the_device_time_zone() {
        val epochMs = 1_700_000_000_000L
        val expected = Instant.ofEpochMilli(epochMs).atZone(ZoneId.systemDefault()).toLocalDateTime()

        assertEquals(expected, MediaIdentity.captureDateLocal(epochMs))
    }
}

class ServerConfigTest {

    @Test
    fun config_survives_a_json_round_trip() {
        // Guards the on-disk format: an update must not silently drop enrolled devices.
        val config = ServerConfig(
            deviceName = "LucaPhone",
            serverUrl = "http://192.168.1.50:5080",
            token = "token-value",
            retentionDays = 14,
            automaticSyncEnabled = true,
            schedule = DeviceSchedule(
                enabled = true,
                frequency = ScheduleFrequency.Weekly,
                hour = 3,
                minute = 30,
                dayOfWeek = 5,
            ),
        )

        val json = kotlinx.serialization.json.Json { encodeDefaults = true }
        val raw = json.encodeToString(ServerConfig.serializer(), config)
        val restored = json.decodeFromString(ServerConfig.serializer(), raw)

        assertEquals(config, restored)
    }

    @Test
    fun automatic_backup_defaults_to_off() {
        val config = ServerConfig(
            deviceName = "LucaPhone",
            serverUrl = "http://192.168.1.50:5080",
            token = "token-value",
            retentionDays = 14,
        )

        assertTrue(!config.automaticSyncEnabled)
        assertTrue(!config.schedule.enabled)
    }

    @Test
    fun configs_written_before_scheduling_existed_still_load() {
        val legacy = """{"deviceName":"OldPhone","serverUrl":"http://nas:5080","token":"t","retentionDays":7}"""

        val restored = kotlinx.serialization.json.Json { ignoreUnknownKeys = true }
            .decodeFromString(ServerConfig.serializer(), legacy)

        assertEquals("OldPhone", restored.deviceName)
        assertTrue(!restored.automaticSyncEnabled)
        assertTrue(!restored.schedule.enabled)
    }
}
