package space.deytt.connect

internal class OpenFluxRouteException(message: String) : IllegalStateException(message)
internal class TunnelVerificationException(message: String, cause: Throwable?) : IllegalStateException(message, cause)
internal class LocalBypassException(message: String, cause: Throwable? = null) : IllegalStateException(message, cause)
