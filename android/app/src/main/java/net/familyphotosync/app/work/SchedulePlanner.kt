package net.familyphotosync.app.work

import net.familyphotosync.app.data.DeviceSchedule
import net.familyphotosync.app.data.ScheduleFrequency
import java.time.DayOfWeek
import java.time.Duration
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.temporal.TemporalAdjusters

/**
 * Pure schedule arithmetic for the server-defined backup window
 * (daily at HH:mm, or weekly on a day of week at HH:mm). Kept Android-free so it is unit-testable.
 */
object SchedulePlanner {

    fun intervalMillis(frequency: ScheduleFrequency): Long = when (frequency) {
        ScheduleFrequency.Daily -> Duration.ofDays(1).toMillis()
        ScheduleFrequency.Weekly -> Duration.ofDays(7).toMillis()
    }

    /** Delay until the next run described by [schedule], relative to [now]. */
    fun nextRunDelayMillis(schedule: DeviceSchedule, now: LocalDateTime = LocalDateTime.now()): Long {
        val time = LocalTime.of(schedule.hour.coerceIn(0, 23), schedule.minute.coerceIn(0, 59))

        val next = when (schedule.frequency) {
            ScheduleFrequency.Daily -> {
                val today = now.toLocalDate().atTime(time)
                if (today.isAfter(now)) today else today.plusDays(1)
            }

            ScheduleFrequency.Weekly -> {
                // Server uses 0 = Sunday … 6 = Saturday; java.time uses MONDAY=1 … SUNDAY=7.
                val isoDay = schedule.dayOfWeek.coerceIn(0, 6).let { if (it == 0) 7 else it }
                val target = DayOfWeek.of(isoDay)
                val day = now.toLocalDate().with(TemporalAdjusters.nextOrSame(target))
                val candidate = day.atTime(time)
                if (candidate.isAfter(now)) candidate else candidate.plusWeeks(1)
            }
        }

        return Duration.between(now, next).toMillis().coerceAtLeast(0)
    }

    /** Human readable summary used on the Settings screen. */
    fun describe(schedule: DeviceSchedule): String {
        val time = "%02d:%02d".format(schedule.hour.coerceIn(0, 23), schedule.minute.coerceIn(0, 59))
        return when (schedule.frequency) {
            ScheduleFrequency.Daily -> "Daily at $time"
            ScheduleFrequency.Weekly -> "Weekly on ${dayName(schedule.dayOfWeek)} at $time"
        }
    }

    fun dayName(dayOfWeek: Int): String = when (dayOfWeek.coerceIn(0, 6)) {
        0 -> "Sunday"
        1 -> "Monday"
        2 -> "Tuesday"
        3 -> "Wednesday"
        4 -> "Thursday"
        5 -> "Friday"
        else -> "Saturday"
    }
}
