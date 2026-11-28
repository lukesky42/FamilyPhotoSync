package net.familyphotosync.app.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import net.familyphotosync.app.media.MediaPermissions

@Composable
fun OnboardingScreen(viewModel: MainViewModel) {
    val context = LocalContext.current
    var showScanner by remember { mutableStateOf(!MediaPermissions.hasAccess(context)) }
    var manualMode by remember { mutableStateOf(false) }

    val cameraPermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted -> if (granted) showScanner = true }

    Column(
        modifier = Modifier
            .verticalScroll(rememberScrollState())
            .padding(ScreenPadding),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Enrol this phone", style = MaterialTheme.typography.titleMedium)
                Text(
                    "On the server open Devices, enrol this phone and press \"Show QR\", then scan it here. " +
                        "The QR contains the server URL, the device name and this phone's access token.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }

        if (showScanner) {
            QrScannerView(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(320.dp)
                    .clip(RoundedCornerShape(12.dp)),
                onDecoded = { payload ->
                    showScanner = false
                    viewModel.enrolFromQr(payload)
                },
            )
        } else {
            Button(onClick = { cameraPermissionLauncher.launch(MediaPermissions.cameraPermission()) }) {
                Text("Open QR scanner")
            }
        }

        TextButton(onClick = { manualMode = !manualMode }) {
            Text(if (manualMode) "Hide manual entry" else "Enter the details manually")
        }

        if (manualMode) {
            ManualEnrolmentCard(viewModel)
        }
    }
}

@Composable
private fun ManualEnrolmentCard(viewModel: MainViewModel) {
    var serverUrl by remember { mutableStateOf("http://192.168.1.50:5080") }
    var token by remember { mutableStateOf("") }
    var deviceName by remember { mutableStateOf("") }
    var retention by remember { mutableStateOf("14") }

    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Manual enrolment", style = MaterialTheme.typography.titleSmall)

            OutlinedTextField(
                value = serverUrl,
                onValueChange = { serverUrl = it },
                label = { Text("Server URL") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = deviceName,
                onValueChange = { deviceName = it },
                label = { Text("Device name (must match the server)") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = token,
                onValueChange = { token = it },
                label = { Text("Device token") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = retention,
                onValueChange = { retention = it.filter(Char::isDigit) },
                label = { Text("Retention days") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )

            Box(Modifier.fillMaxWidth()) {
                Button(
                    onClick = {
                        viewModel.enrolManually(
                            serverUrl = serverUrl,
                            token = token,
                            deviceName = deviceName,
                            retentionDays = retention.toIntOrNull() ?: 14,
                        )
                    },
                    enabled = serverUrl.isNotBlank() && token.isNotBlank(),
                ) {
                    Text("Save configuration")
                }
            }
        }
    }
}
