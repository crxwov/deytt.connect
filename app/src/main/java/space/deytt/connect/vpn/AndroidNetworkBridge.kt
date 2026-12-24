package space.deytt.connect

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.OsConstants
import android.util.Log
import io.nekohasekai.libbox.ExchangeContext
import io.nekohasekai.libbox.InterfaceUpdateListener
import io.nekohasekai.libbox.Libbox
import io.nekohasekai.libbox.LocalDNSTransport
import io.nekohasekai.libbox.NetworkInterfaceIterator
import io.nekohasekai.libbox.StringIterator
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.NetworkInterface
import java.net.UnknownHostException
import java.util.concurrent.ConcurrentHashMap
import io.nekohasekai.libbox.NetworkInterface as LibboxNetworkInterface

/** Android network services required by libbox's local DNS and auto-detection. */
internal class AndroidNetworkBridge(
    context: Context,
    private val onUnderlyingNetworkChanged: ((Network?) -> Unit)? = null,
) {
    companion object {
        private const val TAG = "deytt-network"
        private const val RCODE_NXDOMAIN = 3
    }

    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    private val callbacks = ConcurrentHashMap<InterfaceUpdateListener, ConnectivityManager.NetworkCallback>()
    @Volatile
    private var _currentNetwork: Network? = null
    val currentNetwork: Network? get() = selectUnderlyingNetwork()

    fun resolveHost(domain: String) = underlyingNetwork().getAllByName(domain)

    private val localResolver = object : LocalDNSTransport {
        override fun raw(): Boolean = false

        override fun exchange(ctx: ExchangeContext, message: ByteArray) {
            error("Raw DNS exchange is disabled")
        }

        override fun lookup(ctx: ExchangeContext, network: String, domain: String) {
            val answer = try {
                resolveHost(domain).asSequence()
                    .filter {
                        when {
                            network.endsWith("4") -> it is Inet4Address
                            network.endsWith("6") -> it is Inet6Address
                            else -> true
                        }
                    }
                    .mapNotNull { it.hostAddress }
                    .toList()
            } catch (_: UnknownHostException) {
                ctx.errorCode(RCODE_NXDOMAIN)
                return
            }
            if (answer.isEmpty()) {
                ctx.errorCode(RCODE_NXDOMAIN)
            } else {
                ctx.success(answer.joinToString("\n"))
            }
        }
    }

    fun localDnsTransport(): LocalDNSTransport = localResolver

    fun interfaces(): NetworkInterfaceIterator {
        val interfaces = connectivity.allNetworks.mapNotNull { network ->
            val capabilities = connectivity.getNetworkCapabilities(network) ?: return@mapNotNull null
            if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) return@mapNotNull null
            val link = connectivity.getLinkProperties(network) ?: return@mapNotNull null
            val name = link.interfaceName ?: return@mapNotNull null
            val systemInterface = runCatching { NetworkInterface.getByName(name) }.getOrNull()
                ?: return@mapNotNull null

            LibboxNetworkInterface().apply {
                this.name = name
                index = systemInterface.index
                mtu = runCatching { systemInterface.mtu }.getOrDefault(0)
                dnsServer = StringListIterator(link.dnsServers.mapNotNull { it.hostAddress })
                gateway = StringListIterator(
                    link.routes.asSequence()
                        .filter { it.destination.prefixLength == 0 }
                        .mapNotNull { it.gateway }
                        .filterNot { it.isAnyLocalAddress }
                        .mapNotNull { it.hostAddress }
                        .toList(),
                )
                addresses = StringListIterator(
                    systemInterface.interfaceAddresses.mapNotNull { address ->
                        val host = address.address?.hostAddress?.substringBefore('%') ?: return@mapNotNull null
                        "$host/${address.networkPrefixLength}"
                    },
                )
                type = when {
                    capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> Libbox.InterfaceTypeWIFI
                    capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> Libbox.InterfaceTypeCellular
                    capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> Libbox.InterfaceTypeEthernet
                    else -> Libbox.InterfaceTypeOther
                }
                var interfaceFlags = 0
                if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) {
                    interfaceFlags = OsConstants.IFF_UP or OsConstants.IFF_RUNNING
                }
                if (systemInterface.isLoopback) interfaceFlags = interfaceFlags or OsConstants.IFF_LOOPBACK
                if (systemInterface.isPointToPoint) interfaceFlags = interfaceFlags or OsConstants.IFF_POINTOPOINT
                if (systemInterface.supportsMulticast()) interfaceFlags = interfaceFlags or OsConstants.IFF_MULTICAST
                flags = interfaceFlags
                metered = !capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
            }
        }
        return NetworkListIterator(interfaces)
    }

    fun startDefaultInterfaceMonitor(listener: InterfaceUpdateListener) {
        if (callbacks.containsKey(listener)) return
        val callback = object : ConnectivityManager.NetworkCallback() {
            private var publishedInterface: Pair<String, Int>? = null
            private val capabilitySignatures = HashMap<Network, Int>()

            private fun capabilitySignature(capabilities: NetworkCapabilities): Int {
                var bits = 0
                if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) bits = bits or 1
                if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)) bits = bits or 2
                if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) bits = bits or 4
                if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) bits = bits or 8
                if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) bits = bits or 16
                if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) bits = bits or 32
                if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)) bits = bits or 64
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P &&
                    capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_SUSPENDED)
                ) bits = bits or 128
                return bits
            }

            @Synchronized
            fun refresh() {
                if (callbacks[listener] !== this) return
                val network = selectUnderlyingNetwork()
                if (_currentNetwork != network) {
                    _currentNetwork = network
                    onUnderlyingNetworkChanged?.invoke(network)
                }
                val name = network?.let { connectivity.getLinkProperties(it)?.interfaceName }
                val index = name?.let { runCatching { NetworkInterface.getByName(it)?.index }.getOrNull() }
                val newInterface = if (name != null && index != null) name to index else null
                if (publishedInterface == newInterface) return
                publishedInterface = newInterface
                val isExpensive = network?.let {
                    connectivity.getNetworkCapabilities(it)?.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) == false
                } ?: false
                listener.updateDefaultInterface(name.orEmpty(), index ?: -1, isExpensive, false)
            }

            override fun onAvailable(network: Network) = refresh()
            override fun onCapabilitiesChanged(network: Network, capabilities: NetworkCapabilities) {
                val signature = capabilitySignature(capabilities)
                val previous = capabilitySignatures.put(network, signature)
                if (previous == signature) return
                refresh()
            }
            override fun onLinkPropertiesChanged(network: Network, linkProperties: LinkProperties) {
                if (_currentNetwork == null || network == _currentNetwork) refresh()
            }
            override fun onLost(network: Network) {
                capabilitySignatures.remove(network)
                refresh()
            }
        }
        callbacks[listener] = callback
        val request = NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            .build()
        connectivity.registerNetworkCallback(request, callback)
        runCatching { callback.refresh() }
            .onFailure { Log.w(TAG, "Unable to publish the initial physical network", it) }
    }

    fun closeDefaultInterfaceMonitor(listener: InterfaceUpdateListener) {
        val callback = callbacks.remove(listener) ?: return
        runCatching { connectivity.unregisterNetworkCallback(callback) }
    }

    /** Bind one not-yet-connected libbox socket to the physical network without changing process routing. */
    fun bindSocketToUnderlying(fd: Int) {
        val network = underlyingNetwork()
        ParcelFileDescriptor.fromFd(fd).use { duplicate ->
            network.bindSocket(duplicate.fileDescriptor)
        }
    }

    private fun selectUnderlyingNetwork(): Network? {
        val systemDefault = connectivity.activeNetwork
        val current = _currentNetwork
        return connectivity.allNetworks.mapNotNull { network ->
            val capabilities = connectivity.getNetworkCapabilities(network) ?: return@mapNotNull null
            if (capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ||
                !capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            ) return@mapNotNull null
            val validated = capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)
            val notSuspended = Build.VERSION.SDK_INT < Build.VERSION_CODES.P ||
                capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_SUSPENDED)
            val transportRank = when {
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> 3
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> 2
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> 1
                else -> 0
            }
            RankedNetwork(network, validated, notSuspended, transportRank, network == systemDefault, network == current)
        }.maxWithOrNull(
            compareBy<RankedNetwork>(
                { it.validated },
                { it.notSuspended },
                { it.transportRank },
                { it.isSystemDefault },
                { it.isCurrent },
            ),
        )?.network
    }

    private data class RankedNetwork(
        val network: Network,
        val validated: Boolean,
        val notSuspended: Boolean,
        val transportRank: Int,
        val isSystemDefault: Boolean,
        val isCurrent: Boolean,
    )

    private fun underlyingNetwork(): Network =
        selectUnderlyingNetwork() ?: error("Нет доступной физической сети")
}

internal class StringListIterator(values: List<String>) : StringIterator {
    private val iterator = values.iterator()
    private val size = values.size

    override fun hasNext(): Boolean = iterator.hasNext()
    override fun len(): Int = size
    override fun next(): String = iterator.next()
}

private class NetworkListIterator(values: List<LibboxNetworkInterface>) : NetworkInterfaceIterator {
    private val iterator = values.iterator()

    override fun hasNext(): Boolean = iterator.hasNext()
    override fun next(): LibboxNetworkInterface = iterator.next()
}
