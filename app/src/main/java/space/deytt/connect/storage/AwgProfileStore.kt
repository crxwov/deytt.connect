package space.deytt.connect

import android.content.Context
import org.amnezia.awg.config.Config
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedReader
import java.io.File
import java.io.IOException
import java.io.StringReader

data class AwgProfile(
    val id: String,
    val version: String,
    val label: String,
    val shortLabel: String,
    val config: String,
)

class AwgProfileStore internal constructor(private val directory: File) {
    constructor(context: Context) : this(File(context.filesDir, "subscription"))
    private val indexFile = File(directory, "awg-profiles.json")

    fun profiles(): List<AwgProfile> = profiles(null)

    private fun profiles(routeId: String?): List<AwgProfile> = synchronized(AtomicSubscriptionFile.lock) {
        try {
            AtomicSubscriptionFile.recover(directory)
        } catch (_: IOException) {
            return@synchronized emptyList()
        }
        if (indexFile.isFile) {
            // A damaged optional cache must not prevent importing the main subscription.
            val source = runCatching { JSONArray(indexFile.readText(Charsets.UTF_8)) }.getOrNull()
                ?: return@synchronized emptyList()
            return@synchronized (0 until source.length()).mapNotNull { position ->
                runCatching {
                    val item = source.getJSONObject(position)
                    val version = item.getString("version")
                    if (version !in SUPPORTED_VERSIONS) return@runCatching null
                    val id = item.getString("id")
                    if (routeId != null && id != routeId) return@runCatching null
                    require(id == "awg$version" || id.startsWith("awg$version:"))
                    val name = item.getString("file")
                    require(name.isNotBlank() && File(name).name == name && name.endsWith(".conf"))
                    val file = File(directory, name)
                    require(file.canonicalFile.parentFile == directory.canonicalFile)
                    val config = readFile(name) ?: return@runCatching null
                    validate(config)
                    AwgProfile(
                        id = id,
                        version = version,
                        label = item.getString("label"),
                        shortLabel = item.getString("shortLabel"),
                        config = config,
                    )
                }.getOrNull()
            }
        }
        listOfNotNull(
            readLegacyProfile("awg15.conf", "15"),
            readLegacyProfile("awg31.conf", "31"),
        )
    }

    fun read15(): String? = profiles().firstOrNull { it.version == "15" }?.config
    fun read31(): String? = profiles().firstOrNull { it.version == "31" }?.config
    fun read(id: String): String? = activeProfileForRoute(id)?.config
    fun activeProfileForRoute(routeId: String): AwgProfile? = profiles(routeId).firstOrNull { it.id == routeId }

    fun save(config31: String?) = save(
        listOfNotNull(config31?.let { AwgProfile("awg31", "31", "Основной", "AWG", it) }),
    )

    fun save(profiles: List<AwgProfile>) = saveWithCommit(profiles) {}

    internal fun saveWithCommit(profiles: List<AwgProfile>, commit: () -> Unit) = synchronized(AtomicSubscriptionFile.lock) {
        val supportedProfiles = profiles.filter { it.version in SUPPORTED_VERSIONS }
        supportedProfiles.forEach { validate(it.config) }
        directory.mkdirs()
        val generation = java.util.UUID.randomUUID().toString()
        val activeFiles = mutableSetOf<String>()
        val index = JSONArray()
        try {
            AtomicSubscriptionFile.transaction(directory) {
                supportedProfiles.forEachIndexed { position, profile ->
                    val name = "awg-$generation-${profile.version}-$position.conf"
                    writeAtomic(name, LocalSecretCipher.encrypt(profile.config))
                    activeFiles += name
                    index.put(
                        JSONObject()
                            .put("id", profile.id)
                            .put("version", profile.version)
                            .put("label", profile.label)
                            .put("shortLabel", profile.shortLabel)
                            .put("file", name),
                    )
                }
                writeAtomic(indexFile.name, index.toString())
                commit()
            }
        } catch (failure: Exception) {
            // A retained journal means recovery failed: keep every generation available.
            if (!File(directory, ".subscription-transaction.json").exists()) {
                activeFiles.forEach { File(directory, it).delete() }
            }
            throw failure
        }
        // Old generation is removed only after the durable transaction has committed.
        directory.listFiles { file ->
            file.name.startsWith("awg-") && file.extension == "conf" && file.name !in activeFiles
        }?.forEach(File::delete)
        File(directory, "awg15.conf").delete()
        File(directory, "awg31.conf").delete()
        Unit
    }

    internal fun readConfigText(name: String): String? = File(directory, name)
        .takeIf { it.isFile && it.length() > 0L }
        ?.readText(Charsets.UTF_8)
        ?.let(LocalSecretCipher::decryptOrPlaintext)

    private fun readFile(name: String): String? = readConfigText(name)

    private fun readLegacyProfile(name: String, version: String): AwgProfile? = runCatching {
        readFile(name)?.let {
            validate(it)
            AwgProfile("awg$version", version, "основной", "awg", it)
        }
    }.getOrNull()

    private fun writeAtomic(name: String, content: String) =
        AtomicSubscriptionFile.write(File(directory, name), content)

    companion object {
        private val SUPPORTED_VERSIONS = setOf("15", "31")

        /**
         * Builds the userspace config string with every peer endpoint resolved through
         * the provided underlying-network resolver (Peer.toAwgUserspaceString silently
         * drops endpoint= when process-default DNS fails).
         */
        fun resolveUserspaceEndpoints(parsed: Config, resolve: (String) -> java.net.InetAddress): String {
            val base = parsed.toAwgUserspaceString()
            val peerIterator = parsed.getPeers().iterator()
            val result = StringBuilder()
            var currentPeer: org.amnezia.awg.config.Peer? = null
            var currentHasEndpoint = false
            var peerCount = 0

            fun appendResolvedEndpointIfMissing() {
                val peer = currentPeer ?: return
                if (currentHasEndpoint) return
                val endpoint = peer.getEndpoint().orElse(null)
                    ?: throw IllegalStateException("В профиле AmneziaWG отсутствует endpoint")
                val host = endpoint.getHost()
                val resolvedIp = if (host.matches(Regex("^\\d+\\.\\d+\\.\\d+\\.\\d+$")) || host.contains(':')) {
                    host
                } else {
                    val addr = resolve(host)
                    requireNotNull(addr.hostAddress).substringBefore('%')
                }
                val formatted = if (resolvedIp.contains(':')) "[$resolvedIp]:${endpoint.getPort()}"
                    else "$resolvedIp:${endpoint.getPort()}"
                result.append("endpoint=").append(formatted).append('\n')
                currentHasEndpoint = true
            }

            for (rawLine in base.lines()) {
                val line = rawLine.trim()
                if (line.isEmpty()) continue
                if (line.startsWith("public_key=")) {
                    appendResolvedEndpointIfMissing()
                    currentPeer = if (peerIterator.hasNext()) peerIterator.next() else null
                    currentHasEndpoint = false
                    peerCount++
                } else if (line.startsWith("endpoint=")) {
                    currentHasEndpoint = true
                }
                result.append(line).append('\n')
            }
            appendResolvedEndpointIfMissing()
            check(peerCount > 0) { "В профиле AmneziaWG отсутствует сервер" }
            return result.toString()
        }

        fun validate(content: String?) {
            val raw = content?.takeIf { it.isNotBlank() } ?: throw IllegalArgumentException(
                "Сервер вернул пустой профиль AmneziaWG"
            )
            require(raw.contains("[Interface]") && raw.contains("[Peer]")) {
                "Сервер вернул повреждённый профиль AmneziaWG"
            }
            try {
                val parsed = Config.parse(BufferedReader(StringReader(raw)))
                check(parsed.getInterface().getAddresses().isNotEmpty()) {
                    "В профиле AmneziaWG отсутствует адрес интерфейса"
                }
                check(parsed.getPeers().isNotEmpty()) {
                    "В профиле AmneziaWG отсутствует сервер"
                }
                check(parsed.getPeers().all { peer ->
                    peer.getEndpoint().isPresent && peer.getAllowedIps().isNotEmpty()
                }) {
                    "В профиле AmneziaWG отсутствует endpoint или маршрут"
                }
                check(parsed.getPeers().any { peer ->
                    peer.getAllowedIps().any { allowed -> allowed.getMask() == 0 }
                }) {
                    "В профиле AmneziaWG отсутствует маршрут по умолчанию"
                }
            } catch (error: Exception) {
                if (error is IllegalStateException) throw error
                throw IllegalArgumentException("Сервер вернул несовместимый профиль AmneziaWG", error)
            }
        }
    }
}
