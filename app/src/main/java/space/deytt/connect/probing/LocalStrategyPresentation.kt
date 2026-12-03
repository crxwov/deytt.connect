package space.deytt.connect

internal enum class LocalStrategyCellState { OK, FAILED, CHECKING, PENDING, UNSUPPORTED, UNVERIFIED }

internal object LocalStrategyPresentation {
    fun serviceState(result: LocalStrategyResult, target: String): LocalStrategyCellState {
        val state = fieldState(result.state, result.resources.firstOrNull { it.name == target }?.http)
        if (target != LocalStrategyProbe.YOUTUBE || state != LocalStrategyCellState.OK) return state
        val video = result.resources.firstOrNull { it.name == LocalStrategyProbe.YOUTUBE_VIDEO }
        val mediaState = fieldState(result.state, video?.http)
        return if (mediaState == LocalStrategyCellState.OK && !result.youtubeReachable) LocalStrategyCellState.FAILED
        else mediaState
    }

    fun fieldState(strategyState: String, value: String?): LocalStrategyCellState = when {
        value == "ok" -> LocalStrategyCellState.OK
        value == "unverified" -> LocalStrategyCellState.UNVERIFIED
        value == "unsupported" || value == "—" -> LocalStrategyCellState.UNSUPPORTED
        !value.isNullOrBlank() -> LocalStrategyCellState.FAILED
        strategyState == "running" -> LocalStrategyCellState.CHECKING
        strategyState == "pending" -> LocalStrategyCellState.PENDING
        else -> LocalStrategyCellState.FAILED
    }

    fun pingMillis(result: LocalStrategyResult): Long? {
        val samples = result.resources.mapNotNull { it.millis }.sorted()
        // Pick an observed sample, avoiding a synthetic average for the ping column.
        return samples.getOrNull(samples.size / 2)
    }

    fun pingState(result: LocalStrategyResult): LocalStrategyCellState = when {
        pingMillis(result) != null -> LocalStrategyCellState.OK
        result.state == "running" -> LocalStrategyCellState.CHECKING
        result.state == "pending" -> LocalStrategyCellState.PENDING
        else -> LocalStrategyCellState.FAILED
    }

    fun checkedCount(results: List<LocalStrategyResult>, total: Int): Int =
        results.count { it.state == "complete" || it.state == "failed" }.coerceAtMost(total)

}
