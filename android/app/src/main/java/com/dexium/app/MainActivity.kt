package com.dexium.app

import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.dexium.engine.Engine
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import rikka.shizuku.Shizuku

class MainActivity : ComponentActivity() {
    private val shizukuState = mutableStateOf(ShizukuStatus.CHECKING)

    private val permissionListener = Shizuku.OnRequestPermissionResultListener { _, _ -> refreshShizuku() }
    private val binderListener = Shizuku.OnBinderReceivedListener { refreshShizuku() }
    private val deadListener = Shizuku.OnBinderDeadListener { refreshShizuku() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        Shizuku.addRequestPermissionResultListener(permissionListener)
        Shizuku.addBinderReceivedListenerSticky(binderListener)
        Shizuku.addBinderDeadListener(deadListener)
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 2)
        }
        setContent { DexiumTheme { DexiumApp(shizukuState.value, ::requestShizuku) } }
    }

    override fun onResume() {
        super.onResume()
        refreshShizuku()
    }

    override fun onDestroy() {
        Shizuku.removeRequestPermissionResultListener(permissionListener)
        Shizuku.removeBinderReceivedListener(binderListener)
        Shizuku.removeBinderDeadListener(deadListener)
        super.onDestroy()
    }

    private fun refreshShizuku() {
        shizukuState.value = when {
            !Shizuku.pingBinder() -> if (isInstalled("moe.shizuku.privileged.api")) ShizukuStatus.NOT_RUNNING else ShizukuStatus.NOT_INSTALLED
            Shizuku.isPreV11() -> ShizukuStatus.TOO_OLD
            Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED -> ShizukuStatus.READY
            else -> ShizukuStatus.NEEDS_PERMISSION
        }
    }

    private fun requestShizuku() {
        when (shizukuState.value) {
            ShizukuStatus.NEEDS_PERMISSION -> Shizuku.requestPermission(1)
            ShizukuStatus.NOT_RUNNING -> packageManager.getLaunchIntentForPackage("moe.shizuku.privileged.api")?.let { startActivity(it) }
            ShizukuStatus.NOT_INSTALLED, ShizukuStatus.TOO_OLD ->
                startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://shizuku.rikka.app/download/")))
            else -> Unit
        }
    }

    private fun isInstalled(pkg: String) = runCatching { packageManager.getPackageInfo(pkg, 0) }.isSuccess
}

enum class ShizukuStatus { CHECKING, NOT_INSTALLED, NOT_RUNNING, TOO_OLD, NEEDS_PERMISSION, READY }

@Composable
fun DexiumTheme(content: @Composable () -> Unit) {
    val dark = isSystemInDarkTheme()
    val ctx = LocalContext.current
    val scheme = if (Build.VERSION.SDK_INT >= 31) {
        if (dark) dynamicDarkColorScheme(ctx) else dynamicLightColorScheme(ctx)
    } else if (dark) darkColorScheme() else lightColorScheme()
    MaterialTheme(colorScheme = scheme, content = content)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DexiumApp(shizuku: ShizukuStatus, onShizukuAction: () -> Unit) {
    var showSettings by remember { mutableStateOf(false) }
    Scaffold(topBar = {
        TopAppBar(
            title = { Text(if (showSettings) "Settings" else "Dexium") },
            navigationIcon = { if (showSettings) TextButton(onClick = { showSettings = false }) { Text("Back") } },
            actions = { if (!showSettings) TextButton(onClick = { showSettings = true }) { Text("Settings") } },
        )
    }) { padding ->
        Column(Modifier.padding(padding).fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp)) {
            if (showSettings) SettingsScreen() else HomeScreen(shizuku, onShizukuAction)
        }
    }
}

@Composable
fun HomeScreen(shizuku: ShizukuStatus, onShizukuAction: () -> Unit) {
    val ctx = LocalContext.current
    val settings = remember { AppSettings(ctx) }
    val session by SessionService.state.collectAsState()
    var paired by remember { mutableStateOf(settings.pairedPcs()) }
    var nearby by remember { mutableStateOf(emptyList<FoundPc>()) }
    var pairTarget by remember { mutableStateOf<FoundPc?>(null) }
    var addByAddress by remember { mutableStateOf(false) }

    // Scan while this screen is visible.
    LaunchedEffect(Unit) {
        while (true) {
            nearby = withContext(Dispatchers.IO) { runCatching { PcDiscovery.scan() }.getOrDefault(emptyList()) }
            for (f in nearby) {
                val p = paired.firstOrNull { it.id == f.id }
                if (p != null && (p.host != f.host || p.port != f.port)) settings.updateAddress(p.id, f.host, f.port)
            }
            paired = settings.pairedPcs()
            delay(4000)
        }
    }

    val active = session.state == Engine.STATE_CONNECTING || session.state == Engine.STATE_RUNNING
    if (active || session.state == Engine.STATE_FAILED) {
        Card(Modifier.fillMaxWidth()) {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    if (session.state == Engine.STATE_CONNECTING) {
                        CircularProgressIndicator(Modifier.padding(end = 12.dp).width(20.dp))
                    }
                    Text(
                        when (session.state) {
                            Engine.STATE_RUNNING -> "DeX is on ${session.pcName}"
                            Engine.STATE_CONNECTING -> "Connecting to ${session.pcName}"
                            else -> "Couldn't start DeX"
                        }, style = MaterialTheme.typography.titleMedium)
                }
                if (session.message.isNotEmpty()) Text(session.message, style = MaterialTheme.typography.bodyMedium)
                if (active) Button(onClick = { SessionService.stop(ctx) }) { Text("Stop") }
            }
        }
    }

    if (shizuku != ShizukuStatus.READY && shizuku != ShizukuStatus.CHECKING) {
        Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer)) {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Wireless DeX needs Shizuku", style = MaterialTheme.typography.titleMedium)
                Text(
                    when (shizuku) {
                        ShizukuStatus.NOT_INSTALLED -> "Dexium uses Shizuku to run DeX on a display for your PC. Install Shizuku, start it with Wireless debugging (no computer needed), then come back."
                        ShizukuStatus.NOT_RUNNING -> "Shizuku is installed but not running. Open it and start it (Wireless debugging works without a computer)."
                        ShizukuStatus.TOO_OLD -> "Your Shizuku is too old. Update it."
                        else -> "Allow Dexium to use Shizuku."
                    }, style = MaterialTheme.typography.bodyMedium)
                Button(onClick = onShizukuAction) {
                    Text(when (shizuku) {
                        ShizukuStatus.NOT_INSTALLED, ShizukuStatus.TOO_OLD -> "Get Shizuku"
                        ShizukuStatus.NOT_RUNNING -> "Open Shizuku"
                        else -> "Allow"
                    })
                }
                Text("USB works without Shizuku: see below.", style = MaterialTheme.typography.bodySmall)
            }
        }
    }

    Text("Your PCs", style = MaterialTheme.typography.titleMedium)
    if (paired.isEmpty()) Text("None yet. Start Dexium on your PC; it appears under \"PCs nearby\".", style = MaterialTheme.typography.bodyMedium)
    for (pc in paired) {
        val online = nearby.any { it.id == pc.id }
        Card(Modifier.fillMaxWidth()) {
            Row(Modifier.padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(pc.name, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                    Text(if (online) "Ready - ${pc.host}" else "Not found on this network - last at ${pc.host}",
                        style = MaterialTheme.typography.bodySmall)
                }
                TextButton(onClick = { settings.forgetPc(pc.id); paired = settings.pairedPcs() }) { Text("Forget") }
                Button(enabled = !active && shizuku == ShizukuStatus.READY, onClick = { SessionService.start(ctx, pc) }) { Text("Start DeX") }
            }
        }
    }

    val unpaired = nearby.filter { f -> paired.none { it.id == f.id } }
    Text("PCs nearby", style = MaterialTheme.typography.titleMedium)
    if (unpaired.isEmpty()) Text("Searching... Make sure Dexium is running on the PC and both are on the same network.",
        style = MaterialTheme.typography.bodyMedium)
    for (f in unpaired) {
        Card(Modifier.fillMaxWidth().clickable { pairTarget = f }) {
            Row(Modifier.padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(f.name, style = MaterialTheme.typography.titleSmall)
                    Text(f.host, style = MaterialTheme.typography.bodySmall)
                }
                OutlinedButton(onClick = { pairTarget = f }) { Text("Pair") }
            }
        }
    }
    TextButton(onClick = { addByAddress = true }) { Text("Pair with a PC by its address") }

    HorizontalDivider()
    Text("Over USB", style = MaterialTheme.typography.titleMedium)
    Text("Turn on USB debugging (Settings > Developer options), connect the phone to the PC with a cable, and start Dexium on the PC with --usb. " +
        "The PC starts DeX by itself; this app only needs to be installed. Settings below apply to USB sessions too.",
        style = MaterialTheme.typography.bodyMedium)

    suspend fun pair(host: String, port: Int, code: String) {
        withContext(Dispatchers.IO) { Pairing.pair(settings, host, port, code) }
        paired = settings.pairedPcs()
        pairTarget = null
        addByAddress = false
    }
    pairTarget?.let { target -> PairDialog(target.name, target.host, target.port, onDismiss = { pairTarget = null }, onPair = ::pair) }
    if (addByAddress) PairDialog(null, "", 27183, onDismiss = { addByAddress = false }, onPair = ::pair)
}

@Composable
fun PairDialog(name: String?, initialHost: String, initialPort: Int, onDismiss: () -> Unit, onPair: suspend (String, Int, String) -> Unit) {
    var code by remember { mutableStateOf("") }
    var host by remember { mutableStateOf(initialHost) }
    var port by remember { mutableStateOf(initialPort.toString()) }
    var error by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (name != null) "Pair with $name" else "Pair with a PC") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (name == null) {
                    OutlinedTextField(host, { host = it.trim() }, label = { Text("PC address") }, singleLine = true)
                    OutlinedTextField(port, { port = it.filter(Char::isDigit) }, label = { Text("Port") }, singleLine = true,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number))
                }
                Text("Enter the code shown in the Dexium window on the PC.")
                OutlinedTextField(code, { code = it.filter(Char::isDigit).take(6) }, label = { Text("Pairing code") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword))
                error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
            }
        },
        confirmButton = {
            Button(enabled = !busy && code.length == 6 && host.isNotEmpty(), onClick = {
                busy = true
                error = null
                scope.launch {
                    try {
                        onPair(host, port.toIntOrNull() ?: 27183, code)
                    } catch (e: Exception) {
                        error = e.message
                    }
                    busy = false
                }
            }) { Text(if (busy) "Pairing..." else "Pair") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}

private data class Choice(val key: String, val title: String, val options: List<Pair<String, String>>, val help: String = "")

private val CHOICES = listOf(
    Choice("resolution", "DeX resolution", listOf("pc" to "Match the PC window", "1280x720" to "1280 x 720", "1920x1080" to "1920 x 1080",
        "2560x1440" to "2560 x 1440", "3840x2160" to "3840 x 2160"), "Matching the window also follows resizing and full screen."),
    Choice("maxFps", "Frame rate", listOf("30" to "30 fps", "60" to "60 fps", "90" to "90 fps", "120" to "120 fps")),
    Choice("codec", "Video codec", listOf("auto" to "Automatic (H.265 when possible)", "h264" to "H.264", "h265" to "H.265 (HEVC)", "av1" to "AV1")),
    Choice("bitrateMbps", "Video bitrate", listOf("0" to "Automatic", "8" to "8 Mb/s", "16" to "16 Mb/s", "24" to "24 Mb/s", "40" to "40 Mb/s",
        "60" to "60 Mb/s"), "Dexium lowers it by itself when the network can't keep up."),
    Choice("audioCodec", "Sound format", listOf("opus" to "Opus (compressed)", "raw" to "Uncompressed PCM (USB)")),
    Choice("keyboard", "Keyboard", listOf("uhid" to "Physical keyboard (uses the phone's layout)", "inject" to "Key events (fallback)")),
    Choice("displayStrategy", "DeX display", listOf("virtual" to "Virtual display (recommended)", "overlay" to "Simulated secondary display"),
        "Try the other one if DeX doesn't start on your phone."),
)

private val SWITCHES = listOf(
    Triple("audio", "Play the phone's sound on the PC", "The phone's speaker stays quiet while DeX runs."),
    Triple("screenOff", "Turn the phone's screen off", "The phone keeps running DeX; press its power button to turn the screen back on."),
    Triple("desktopSettings", "Enable desktop mode on external displays", "Turns on the Android settings DeX needs for secondary displays, for the session only."),
    Triple("systemDecorations", "Show the taskbar and system bars", ""),
)

@Composable
fun SettingsScreen() {
    val ctx = LocalContext.current
    val settings = remember { AppSettings(ctx) }
    var version by remember { mutableStateOf(0) }
    var open by remember { mutableStateOf<Choice?>(null) }

    for (c in CHOICES) {
        val current = remember(version) { settings.get(c.key) }
        Column(Modifier.fillMaxWidth().clickable { open = c }.padding(vertical = 6.dp)) {
            Text(c.title, style = MaterialTheme.typography.titleSmall)
            Text(c.options.firstOrNull { it.first == current }?.second ?: current, style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.primary)
            if (c.help.isNotEmpty()) Text(c.help, style = MaterialTheme.typography.bodySmall)
        }
    }
    HorizontalDivider()
    for ((key, title, help) in SWITCHES) {
        val on = remember(version) { settings.get(key) == "true" }
        Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleSmall)
                if (help.isNotEmpty()) Text(help, style = MaterialTheme.typography.bodySmall)
            }
            Spacer(Modifier.width(12.dp))
            Switch(checked = on, onCheckedChange = { settings.set(key, it.toString()); version++ })
        }
    }
    HorizontalDivider()
    var dpi by remember { mutableStateOf(settings.get("dpi").takeIf { it != "0" } ?: "") }
    OutlinedTextField(dpi, {
        dpi = it.filter(Char::isDigit).take(3)
        settings.set("dpi", dpi.ifEmpty { "0" })
    }, label = { Text("DeX density (dpi); empty = automatic") }, singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.fillMaxWidth())
    Text("Settings apply to the next session.", style = MaterialTheme.typography.bodySmall)

    open?.let { c ->
        val current = settings.get(c.key)
        AlertDialog(
            onDismissRequest = { open = null },
            title = { Text(c.title) },
            text = {
                Column {
                    for ((value, label) in c.options) {
                        Row(Modifier.fillMaxWidth().clickable { settings.set(c.key, value); version++; open = null },
                            verticalAlignment = Alignment.CenterVertically) {
                            RadioButton(selected = value == current, onClick = { settings.set(c.key, value); version++; open = null })
                            Text(label)
                        }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { open = null }) { Text("Close") } },
        )
    }

}
