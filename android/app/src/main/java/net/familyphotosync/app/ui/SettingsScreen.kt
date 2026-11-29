package net.familyphotosync.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import net.familyphotosync.app.data.ScanScope
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.work.SchedulePlanner
import java.time.Duration

@Composable
fun SettingsScreen(viewModel: MainViewModel) {
    val config = viewModel.config

    Column(
        modifier = Modifier
            .verticalScroll(rememberScrollState())
            .padding(ScreenPadding),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Backup policy", style = MaterialTheme.typography.titleMedium)

                InfoRow("Device name", config?.deviceName ?: "not enrolled")
                InfoRow("Server", config?.serverUrl ?: "—")
                InfoRow("Retention", "${config?.retentionDays ?: 0} day(s) after server verification")
                InfoRow("Keep on device", "${viewModel.localPolicy.keepDays} day(s) minimum (phone)")
                InfoRow("Confirmed items", viewModel.verifiedCount.toString())

                HorizontalDivider()

                NasTargetEditor(viewModel, config)
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("Automatic backup", style = MaterialTheme.typography.titleMedium)

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(Modifier.weight(1f)) {
                        Text("Back up on a schedule", style = MaterialTheme.typography.bodyMedium)
                        Text(
                            "Off by default. Manual backup always works.",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Switch(
                        checked = config?.automaticSyncEnabled == true,
                        onCheckedChange = { viewModel.setAutomaticSync(it) },
                        enabled = config != null,
                    )
                }

                HorizontalDivider()

                InfoRow(
                    "Server schedule",
                    when {
                        config == null -> "not enrolled"
                        !config.schedule.enabled -> "disabled on the server"
                        else -> SchedulePlanner.describe(config.schedule)
                    },
                )

                if (config != null && config.automaticSyncEnabled && config.schedule.enabled) {
                    InfoRow(
                        "Next automatic run",
                        "in ${formatDelay(SchedulePlanner.nextRunDelayMillis(config.schedule))}",
                    )
                }

                Text(
                    "The schedule (daily HH:mm or weekly day + HH:mm) is configured per device by the " +
                        "administrator in the server's Devices page. A run starts only when this switch is on, " +
                        "the server schedule is enabled and the phone is on Wi-Fi; it is promoted to a foreground " +
                        "data-sync service so long 4K video uploads survive the screen turning off.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }

        LocalPolicyCard(viewModel)

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
            Button(
                onClick = { viewModel.scheduleBackgroundSync() },
                enabled = config != null,
                modifier = Modifier.weight(1f),
            ) {
                Text("Queue background pass")
            }

            OutlinedButton(
                onClick = { viewModel.forgetEnrolment() },
                enabled = config != null,
            ) {
                Text("Un-enrol")
            }
        }

        if (config != null) {
            Text(
                "Un-enrol removes the server settings and the local sync history, so the next enrolment " +
                    "verifies every file again. Archived files are never touched.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("About", style = MaterialTheme.typography.titleMedium)
                Text(
                    "FamilyPhotoSync uploads original-quality photos and videos to the household NAS. " +
                        "Files land in {YYYY}/{MM}/{device}/ using the EXIF capture date (monthly layout), and " +
                        "duplicates are skipped by SHA-256.",
                    style = MaterialTheme.typography.bodySmall,
                )
                HorizontalDivider()
                Text("Android 8.0 (API 26) or newer", style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}

@Composable
private fun NasTargetEditor(viewModel: MainViewModel, config: ServerConfig?) {
    val saved = config?.targetNasRoot
    var value by remember(saved) { mutableStateOf(saved.orEmpty()) }
    val effective = config?.targetNasRootEffective
    val leaf = config?.targetSubfolder ?: config?.deviceName

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            "NAS target path",
            style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )

        OutlinedTextField(
            value = value,
            onValueChange = { value = it },
            label = { Text("Full path for this phone") },
            supportingText = {
                Text(
                    buildString {
                        append("Files land in the chosen path + {yyyy}/{MM}")
                        if (!leaf.isNullOrBlank()) append("/").append(leaf)
                        append(".")
                        if (!effective.isNullOrBlank()) append(" Currently: ").append(effective).append(".")
                        append(" Blank = the NAS share from the server Settings.")
                    },
                )
            },
            singleLine = true,
            modifier = Modifier.fillMaxWidth(),
        )

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Button(
                onClick = { viewModel.saveNasTargetRoot(value) },
                enabled = config != null,
                modifier = Modifier.weight(1f),
            ) {
                Text("Save NAS path")
            }

            OutlinedButton(
                onClick = {
                    value = ""
                    viewModel.saveNasTargetRoot("")
                },
                enabled = config != null,
            ) {
                Text("Use default")
            }
        }
    }
}

@Composable
private fun LocalPolicyCard(viewModel: MainViewModel) {
    val policy = viewModel.localPolicy
    var prefix by remember(policy) { mutableStateOf(policy.skipPrefix) }
    var keepDays by remember(policy) { mutableStateOf(policy.keepDays.toString()) }
    var ignoreOlder by remember(policy) { mutableStateOf(policy.ignoreOlderThanDays.toString()) }
    var scope by remember(policy) { mutableStateOf(policy.scanScope) }

    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("On this phone", style = MaterialTheme.typography.titleMedium)
            Text(
                "These rules are stored on this device only; the server cannot change them.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )

            Text(
                "What to back up",
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )

            ScanScopeOptions.forEach { option ->
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .selectable(
                            selected = scope == option.scope,
                            role = Role.RadioButton,
                            onClick = { scope = option.scope },
                        ),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    RadioButton(selected = scope == option.scope, onClick = null)
                    Column(Modifier.padding(start = 4.dp)) {
                        Text(option.title, style = MaterialTheme.typography.bodyMedium)
                        Text(
                            option.hint,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }

            OutlinedTextField(
                value = prefix,
                onValueChange = { prefix = it },
                label = { Text("Keep prefix") },
                supportingText = {
                    Text("Files whose name starts with this prefix are never deleted. Empty disables it.")
                },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )

            OutlinedTextField(
                value = keepDays,
                onValueChange = { keepDays = it },
                label = { Text("Keep the newest photos for (days)") },
                supportingText = {
                    Text("Verified copies younger than this stay on the phone. 0 = no phone-side minimum.")
                },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )

            OutlinedTextField(
                value = ignoreOlder,
                onValueChange = { ignoreOlder = it },
                label = { Text("Ignore media older than (days)") },
                supportingText = {
                    Text("Blank or -1 = off; older media is not scanned or uploaded at all.")
                },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )

            Button(
                onClick = { viewModel.saveLocalPolicy(prefix, keepDays, ignoreOlder, scope) },
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text("Save on-device policy")
            }
        }
    }
}

private data class ScanScopeOption(val scope: ScanScope, val title: String, val hint: String)

private val ScanScopeOptions = listOf(
    ScanScopeOption(
        scope = ScanScope.CAMERA_ROLL,
        title = "Camera roll only",
        hint = "Everything under DCIM (what the camera app saves). Screenshots, WhatsApp " +
            "and other downloads stay off the NAS.",
    ),
    ScanScopeOption(
        scope = ScanScope.CAMERA_ROLL_AND_SCREENSHOTS,
        title = "Camera roll + screenshots",
        hint = "Also includes the Screenshots folders (DCIM/Screenshots, Pictures/Screenshots).",
    ),
    ScanScopeOption(
        scope = ScanScope.ALL_MEDIA,
        title = "Everything",
        hint = "Every image and video MediaStore lists, including WhatsApp and other downloads.",
    ),
)

@Composable
private fun InfoRow(label: String, value: String) {
    Column {
        Text(label, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodyMedium)
    }
}

private fun formatDelay(millis: Long): String {
    val duration = Duration.ofMillis(millis.coerceAtLeast(0))
    val hours = duration.toHours()
    val minutes = duration.toMinutes() % 60
    return if (hours > 0) "${hours}h ${minutes}m" else "${minutes}m"
}
