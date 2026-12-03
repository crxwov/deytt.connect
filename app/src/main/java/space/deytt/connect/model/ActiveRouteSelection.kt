package space.deytt.connect

/** A country/route pair parsed only from sing-box outbound tags, never from IP geolocation. */
data class ActiveRouteSelection(
    val exitCountry: String,
    val routeKey: String,
    val outboundTag: String = "",
) {
    companion object {
        private val directRoute = Regex("^route:(NL|DE|FI|RU|IT)(?::|$)", RegexOption.IGNORE_CASE)

        fun configuredAutoRoute(
            selected: SelectedRoute,
            outboundTag: String?,
            routes: List<DeyttRoute>,
            connected: Boolean,
        ): DeyttRoute? {
            if (!connected || selected.id != "auto" || selected.protocol != RouteProtocol.AUTO) return null
            val tag = outboundTag?.trim()?.takeIf(String::isNotEmpty) ?: return null
            return routes.firstOrNull { it.configTag == tag && it.protocol != RouteProtocol.AUTO }
        }

        internal fun resolveOutboundTag(groupTag: String, selections: Map<String, String>): String? {
            val visited = mutableSetOf<String>()
            var tag = groupTag
            while (visited.add(tag)) {
                val selected = selections[tag] ?: return tag.takeUnless { it == groupTag }
                if (selected.isBlank()) return null
                tag = selected
            }
            return null
        }

        fun autoRouteLabel(route: DeyttRoute): String {
            val protocol = route.protocol.title.lowercase(java.util.Locale.ROOT).replace(" ", "")
            val transport = route.transportLabel.takeUnless { it.isBlank() || it.equals(route.protocol.title, ignoreCase = true) }
            val label = if (transport == null) protocol else "$protocol+${transport.lowercase(java.util.Locale.ROOT)}"
            return "${route.countryCode.lowercase(java.util.Locale.ROOT)}./$label"
        }

        fun fromOutboundTag(tag: String): ActiveRouteSelection? {
            val normalized = tag.trim()
            if (normalized == XrayRouteProfile.AUTO_TAG) return ActiveRouteSelection("", "", normalized)
            if (normalized.equals("route:DE:LTE", ignoreCase = true) || normalized.startsWith("route:RU-DE:", ignoreCase = true)) {
                return ActiveRouteSelection("DE", "ru-de", normalized)
            }
            val country = directRoute.find(normalized)?.groupValues?.get(1)?.uppercase() ?: return null
            val routeKey = when (country) {
                "NL" -> "nl"
                "DE" -> "de"
                "FI" -> "fi"
                "RU" -> "ru"
                "IT" -> "it"
                else -> return null
            }
            return ActiveRouteSelection(country, routeKey, normalized)
        }
    }
}
