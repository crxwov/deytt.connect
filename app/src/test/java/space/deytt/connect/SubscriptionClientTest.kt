package space.deytt.connect

import java.io.IOException
import java.util.ArrayDeque
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

class SubscriptionClientTest {

    @Test fun stripsRetiredCupsWarningFromExistingInstallations() {
        val awg = "amneziawg 3.1 не удалось обновить"
        val cups = "сервер обхода cups временно недоступен или занят."
        assertEquals(awg, SubscriptionClient.activeSubscriptionWarning("$awg\n$cups"))
        assertEquals(null, SubscriptionClient.activeSubscriptionWarning(cups))
    }

    private fun cupsProfile(expiry: Long): OpenFluxProfile {
        val room = LocalBase64.encode("[\"12345678-1234-1234-1234-123456789abc\"]".toByteArray())
            .replace('+', '-').replace('/', '_').trimEnd('=')
        val payload = """{"version":1,"profiles":[{"id":"openflux:DE","country":"DE","label":"германия","expires_at":$expiry,"secret":"${"A".repeat(43)}","context":"test-channel-context","transports":[{"type":"cupsonline","name":"cupsonline","url":"$room","priority":100}]}]}"""
        return OpenFluxProfile.parse(payload, expiry - 1800).single()
    }

    @Test fun unavailableCupsGivesSafeActionableErrorWithoutRemovingOtherRoutes() {
        val result = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ ->
                SubscriptionClient.SubscriptionHttpResponse(503, """{"error":"private-controller-detail"}""")
            })
        assertTrue(result.keepPrevious)
        val error = runCatching { result.requireProfiles(emptyList()) }.exceptionOrNull()
        assertTrue(error is OpenFluxUnavailableException)
        assertTrue(error!!.message.orEmpty().contains("Cups"))
        assertTrue(error.message.orEmpty().contains("занят"))
        assertFalse(error.message.orEmpty().contains("private-controller-detail"))
        val config = """{"outbounds":[{"type":"selector","tag":"автоподбор"},{"type":"vless","tag":"route:DE:VLESS"},{"type":"trojan","tag":"route:RU-DE:CHAIN"}]}"""
        val routes = RouteCatalog.from(config, emptyList(), result.profiles)
        assertFalse(routes.any { it.id == "openflux:DE" })
        assertTrue(routes.any { it.id == "route:DE:VLESS" })
        assertEquals(RouteProtocol.AUTO, routes.first().protocol)
    }

    @Test fun transientCupsOutageRetainsOnlyUnexpiredLeaseAndDenialNeverReusesIt() {
        val now = System.currentTimeMillis() / 1000
        val current = cupsProfile(now + 1800)
        val outage = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> throw IOException("private URL or credential") })
        assertEquals(listOf(current), outage.requireProfiles(listOf(current), now))
        assertTrue(runCatching { outage.requireProfiles(listOf(current), now + 1800) }.exceptionOrNull()
            is OpenFluxUnavailableException)
        val denied = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(409) })
        assertFalse(denied.keepPrevious)
        assertTrue(denied.availableProfiles(listOf(current), now).isEmpty())
        val error = runCatching { denied.requireProfiles(listOf(current), now) }.exceptionOrNull()
        assertTrue(error is OpenFluxUnavailableException)
        assertTrue(error!!.message.orEmpty().contains("лимит устройств"))
        assertFalse(outage.warning.orEmpty().contains("private URL"))
    }

    @Test fun explicitlyRevokedCupsAndMissingEndpointCannotUseExpiredOrForeignFallback() {
        val now = System.currentTimeMillis() / 1000
        val current = cupsProfile(now + 1800)
        val revoked = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(200,
                """{"version":1,"profiles":[]}""") })
        assertTrue(revoked.availableProfiles(listOf(current), now).isEmpty())
        assertTrue(runCatching { revoked.requireProfiles(listOf(current), now) }.exceptionOrNull()
            is OpenFluxUnavailableException)
        val missing = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(404) })
        val error = runCatching { missing.requireProfiles(emptyList(), now) }.exceptionOrNull()
        assertTrue(error is OpenFluxUnavailableException)
        assertTrue(error!!.message.orEmpty().contains("не поддерживает"))
    }

    @Test fun openFluxUsesSameSubscriptionAndDistinguishesRevocationFromOutage() {
        val unavailable = SubscriptionClient.fetchOpenFluxProfiles(
            SubscriptionClient.normalizeBaseUrlForTest("https://deytt.space/sub/token?format=singbox&app=1"),
            SubscriptionClient.SubscriptionHttpTransport { url, accept ->
                assertTrue(url.contains("format=openflux"))
                assertTrue(url.contains("app=1"))
                assertFalse(url.contains("format=singbox"))
                assertEquals("application/json", accept)
                SubscriptionClient.SubscriptionHttpResponse(404)
            })
        assertTrue(unavailable.keepPrevious)
        val revoked = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(200,
                """{"version":1,"profiles":[]}""") })
        assertFalse(revoked.keepPrevious)
        assertTrue(revoked.profiles.isEmpty())
        val denied = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(409) })
        assertFalse(denied.keepPrevious)
        val malformed = SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
            SubscriptionClient.SubscriptionHttpTransport { _, _ -> SubscriptionClient.SubscriptionHttpResponse(200, "bad json") })
        assertTrue(malformed.keepPrevious)
        assertFalse(malformed.warning.isNullOrBlank())
    }

    @Test fun interruptedOpenFluxFetchPreservesCancellation() {
        Thread.currentThread().interrupt()
        try {
            val error = runCatching { SubscriptionClient.fetchOpenFluxProfiles("https://deytt.space/sub/token",
                SubscriptionClient.SubscriptionHttpTransport { _, _ -> fail("Unexpected request"); error("unreachable") }) }.exceptionOrNull()
            assertTrue(error is SubscriptionCancelledException)
        } finally { Thread.interrupted() }
    }

    @Test
    fun longServerBackoffReturnsControlWithoutHammeringEndpoint() {
        val transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(429, retryAfterMillis = 60_000))
        val error = runCatching {
            SubscriptionClient.requestForTest("https://deytt.space/sub/token", "application/json", true, transport)
        }.exceptionOrNull()
        assertTrue(error is SubscriptionHttpFailure)
        assertEquals(1, transport.calls.size)
    }

    @Test
    fun parsesBothRetryAfterFormatsAndBoundsUntrustedValues() {
        assertEquals(2_000L, SubscriptionClient.parseRetryAfter("2"))
        assertEquals(86_400_000L, SubscriptionClient.parseRetryAfter("9999999999999"))
        assertEquals(2_000L, SubscriptionClient.parseRetryAfter("Thu, 01 Jan 1970 00:00:02 GMT", 0))
        assertEquals(null, SubscriptionClient.parseRetryAfter("garbage"))
    }

    @Test
    fun retriesDnsAndConnectFailuresWithBoundedAttempts() {
        val transport = FakeTransport(java.net.UnknownHostException(), java.net.ConnectException(), java.io.EOFException())
        val error = runCatching {
            SubscriptionClient.requestForTest("https://deytt.space/sub/token", "application/json", true, transport)
        }.exceptionOrNull()
        assertTrue(error is java.io.EOFException)
        assertEquals(3, transport.calls.size)
    }

    @Test
    fun interruptedImportNeverMakesNetworkRequestOrSwallowsCancellationAsOptional() {
        val transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(200))
        Thread.currentThread().interrupt()
        try {
            val error = runCatching {
                SubscriptionClient.fetchAwgProfilesForTest("https://deytt.space/sub/token", "amneziawg31", "31", transport)
            }.exceptionOrNull()
            assertTrue(error is SubscriptionCancelledException)
            assertTrue(Thread.currentThread().isInterrupted)
            assertTrue(transport.calls.isEmpty())
        } finally { Thread.interrupted() }
    }

    @Test
    fun partialHttpResponseCannotBecomeAValidProfile() {
        val transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(206, body = "partial"))
        val error = runCatching {
            SubscriptionClient.requestForTest("https://deytt.space/sub/token", "application/json", true, transport)
        }.exceptionOrNull()
        assertTrue(error is SubscriptionPayloadException)
        assertEquals(1, transport.calls.size)
    }

    @Test
    fun rejectsUnexpectedTlsPortBeforeSendingIdentity() {
        assertTrue(runCatching {
            SubscriptionClient.normalizeBaseUrlForTest("https://deytt.space:8443/sub/token")
        }.exceptionOrNull() is IllegalArgumentException)
    }

    @Test
    fun malformedAwgManifestDoesNotSilentlyDropProfiles() {
        val result = SubscriptionClient.fetchAwgProfilesForTest("https://deytt.space/sub/token", "amneziawg31", "31",
            FakeTransport(SubscriptionClient.SubscriptionHttpResponse(200, VALID_AWG31_CONFIG,
                awgServers = "[{\"id\":\"nl\"},{\"id\":\"nl\"}]")))
        assertEquals(SubscriptionClient.AwgFetchState.TRANSIENT_FAILURE, result.state)
    }

    @Test
    fun canonicalizesFormatServerIdAndPreservesDuplicateSafeQueryValues() {
        assertEquals(
            "https://deytt.space/sub/token?keep=one&keep=two&lang=ru",
            SubscriptionClient.normalizeBaseUrlForTest(
                "https://deytt.space/sub/token?format=hysteria&keep=one&keep=two&server_id=old&lang=ru#fragment",
            ),
        )
    }

    @Test
    fun stripsTrailingAddLauncherSuffixFromSubscriptionTokenUrl() {
        assertEquals(
            "https://getmy.deytt.space/sub/token/abc123",
            SubscriptionClient.normalizeBaseUrlForTest(
                "https://getmy.deytt.space/sub/token/abc123/add",
            ),
        )
        assertEquals(
            "https://getmy.deytt.space/sub/token/abc123?lang=ru",
            SubscriptionClient.normalizeBaseUrlForTest(
                "https://getmy.deytt.space/sub/token/abc123/add/?lang=ru",
            ),
        )
    }

    @Test
    fun retries502ThenReturnsResponse() {
        val transport = FakeTransport(
            SubscriptionClient.SubscriptionHttpResponse(502),
            SubscriptionClient.SubscriptionHttpResponse(200, body = "ok"),
        )

        val response = SubscriptionClient.requestForTest(
            "https://deytt.space/sub/token?format=singbox",
            "application/json",
            required = true,
            transport = transport,
        )

        assertEquals("ok", response?.body)
        assertEquals(2, transport.calls.size)
    }

    @Test
    fun retriesWrappedUnexpectedEof() {
        val transport = FakeTransport(
            IOException("wrapped", IOException("unexpected end of stream")),
            SubscriptionClient.SubscriptionHttpResponse(200, body = "ok"),
        )

        val response = SubscriptionClient.requestForTest(
            "https://deytt.space/sub/token?format=singbox",
            "application/json",
            required = true,
            transport = transport,
        )

        assertEquals("ok", response?.body)
        assertEquals(2, transport.calls.size)
    }

    @Test
    fun optional404DoesNotBecomeAnImportFailure() {
        val response = SubscriptionClient.requestForTest(
            "https://deytt.space/sub/token?format=amneziawg31",
            "text/plain",
            required = false,
            transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(404)),
        )

        assertEquals(null, response)
    }

    @Test
    fun redirectIsRejectedWithoutFollowingBearerUrl() {
        val error = runCatching {
            SubscriptionClient.requestForTest(
                "https://deytt.space/sub/token?format=singbox",
                "application/json",
                required = true,
                transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(302)),
            )
        }.exceptionOrNull()

        assertTrue(error is SubscriptionHttpFailure)
        assertEquals(302, (error as SubscriptionHttpFailure).statusCode)
    }

    @Test
    fun failedServerIdDoesNotHideSuccessfulAwgServers() {
        val servers = """
            [{"id":"nl","label":"Нидерланды","short_label":"NL"},
             {"id":"de","label":"Германия","short_label":"DE"}]
        """.trimIndent()
        val transport = object : SubscriptionClient.SubscriptionHttpTransport {
            override fun get(url: String, accept: String) = when {
                url.contains("server_id=nl") -> SubscriptionClient.SubscriptionHttpResponse(502)
                url.contains("server_id=de") -> SubscriptionClient.SubscriptionHttpResponse(200, body = VALID_AWG_CONFIG)
                else -> SubscriptionClient.SubscriptionHttpResponse(200, awgServers = servers)
            }
        }

        val result = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            transport,
        )

        assertEquals(SubscriptionClient.AwgFetchState.PARTIAL_FAILURE, result.state)
        assertEquals(listOf("awg31:de"), result.profiles.map(AwgProfile::id))
        assertEquals(setOf("nl"), result.failedIds)
        assertTrue(result.warning.orEmpty().contains("часть серверов временно не ответила"))
        assertTrue(result.warning.orEmpty().contains("если нужной точки нет"))
        assertFalse(result.warning.orEmpty().contains("IP"))
    }

    @Test
    fun keepsManifestConfigWhenPerServerFetchFails() {
        AwgProfileStore.validate(VALID_AWG31_CONFIG)
        val result = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            FakeTransport(
                SubscriptionClient.SubscriptionHttpResponse(
                    200,
                    body = VALID_AWG31_CONFIG,
                    awgServers = """
                        [{"id":"nl","label":"Нидерланды","short_label":"NL"},
                         {"id":"de","label":"Германия","short_label":"DE"}]
                    """.trimIndent(),
                ),
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
            ),
        )

        assertEquals(SubscriptionClient.AwgFetchState.PARTIAL_FAILURE, result.state)
        assertEquals(listOf("awg31:nl"), result.profiles.map(AwgProfile::id))
        assertEquals(setOf("de"), result.failedIds)
        assertTrue(result.warning.orEmpty().contains("Доступные точки уже добавлены"))
    }

    @Test
    fun importsOnlyTheSupportedAmnezia31Family() {
        AwgProfileStore.validate(VALID_AWG31_CONFIG)
        val awg31 = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            FakeTransport(
                SubscriptionClient.SubscriptionHttpResponse(
                    200,
                    body = VALID_AWG31_CONFIG,
                    awgServers = "[{\"id\":\"de\",\"label\":\"Германия\",\"short_label\":\"DE\"}]",
                ),
            ),
        )

        assertEquals(SubscriptionClient.AwgFetchState.AVAILABLE, awg31.state)
        assertEquals("awg31:de", awg31.profiles.single().id)
        AwgProfileStore.validate(awg31.profiles.single().config)
    }

    @Test
    fun fetchesBothRealAwgGenerationsAndPreservesItalianServerMetadata() {
        AwgProfileStore.validate(VALID_AWG_CONFIG)
        AwgProfileStore.validate(VALID_AWG31_CONFIG)
        val formats = java.util.concurrent.ConcurrentLinkedQueue<String>()
        val transport = object : SubscriptionClient.SubscriptionHttpTransport {
            override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
                val format = java.net.URI(url).rawQuery.orEmpty().substringAfter("format=")
                formats.add(format)
                val current = format == "amneziawg31"
                val point = if (current) "31" else "01"
                return SubscriptionClient.SubscriptionHttpResponse(
                    200, body = if (current) VALID_AWG31_CONFIG else VALID_AWG_CONFIG,
                    awgServers = """[{"id":"it-$point","label":"Milano $point","short_label":"IT"}]""",
                )
            }
        }

        val results = SubscriptionClient.fetchAwgGenerationsForTest("https://deytt.space/sub/token", transport)
        val profiles = results.flatMap { it.profiles }

        assertEquals(
            listOf("amneziawg", "amneziawg31"),
            formats.sorted(),
        )
        assertEquals(listOf("15", "31"), profiles.map(AwgProfile::version))
        assertEquals(listOf("awg15:it-01", "awg31:it-31"), profiles.map(AwgProfile::id))
        assertEquals(listOf("IT", "IT"), profiles.map(AwgProfile::shortLabel))
        assertTrue(profiles.all { it.config.contains("[Peer]") })
    }

    @Test
    fun unavailableLegacyFormatDoesNotHideAvailable31Profiles() {
        val results = SubscriptionClient.fetchAwgGenerationsForTest(
            "https://deytt.space/sub/token",
            object : SubscriptionClient.SubscriptionHttpTransport {
                override fun get(url: String, accept: String) = if (url.contains("format=amneziawg31"))
                    SubscriptionClient.SubscriptionHttpResponse(200, VALID_AWG31_CONFIG)
                else SubscriptionClient.SubscriptionHttpResponse(404)
            },
        )

        assertEquals(SubscriptionClient.AwgFetchState.NOT_AVAILABLE, results[0].state)
        assertEquals(SubscriptionClient.AwgFetchState.AVAILABLE, results[1].state)
        assertTrue(results[0].profiles.isEmpty())
        assertEquals(listOf("awg31"), results[1].profiles.map(AwgProfile::id))
    }

    @Test
    fun timedOutLegacyFormatDoesNotHideAvailable31Profiles() {
        val results = SubscriptionClient.fetchAwgGenerationsForTest(
            "https://deytt.space/sub/token",
            object : SubscriptionClient.SubscriptionHttpTransport {
                override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
                    if (url.contains("format=amneziawg31")) return SubscriptionClient.SubscriptionHttpResponse(200, VALID_AWG31_CONFIG)
                    throw SubscriptionDeadlineException()
                }
            },
        )

        assertEquals(SubscriptionClient.AwgFetchState.TRANSIENT_FAILURE, results[0].state)
        assertEquals(SubscriptionClient.AwgFetchState.AVAILABLE, results[1].state)
        assertTrue(results[0].profiles.isEmpty())
        assertEquals(listOf("awg31"), results[1].profiles.map(AwgProfile::id))
    }

    @Test
    fun slowAwgManifestAndParallelServerFetchesFitIndependentGenerationBudgets() {
        val elapsedNanos = mapOf(
            "amneziawg" to java.util.concurrent.atomic.AtomicLong(),
            "amneziawg31" to java.util.concurrent.atomic.AtomicLong(),
        )
        val budgets = elapsedNanos.mapValues { (_, clock) ->
            SubscriptionClient.newAwgRequestBudget { clock.get() }
        }
        val serverList = """
            [{"id":"nl","label":"Нидерланды","short_label":"NL"},
             {"id":"de","label":"Германия","short_label":"DE"},
             {"id":"fi","label":"Финляндия","short_label":"FI"},
             {"id":"it","label":"Италия","short_label":"IT"},
             {"id":"se","label":"Швеция","short_label":"SE"},
             {"id":"fr","label":"Франция","short_label":"FR"},
             {"id":"pl","label":"Польша","short_label":"PL"}]
        """.trimIndent()
        val transport = object : SubscriptionClient.SubscriptionHttpTransport {
            override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
                val format = if (url.contains("format=amneziawg31")) "amneziawg31" else "amneziawg"
                val clock = elapsedNanos.getValue(format)
                if (url.contains("server_id=")) {
                    // Six child downloads need two parallel waves after the slow manifest.
                    val serverId = url.substringAfter("server_id=")
                    val finishedAt = if (serverId in setOf("de", "fi", "it", "se")) {
                        7_500_000_000L
                    } else {
                        11_000_000_000L
                    }
                    clock.updateAndGet { current -> maxOf(current, finishedAt) }
                } else {
                    clock.set(4_000_000_000L)
                }
                budgets.getValue(format).check()
                val is31 = format == "amneziawg31"
                return SubscriptionClient.SubscriptionHttpResponse(
                    200,
                    body = if (is31) VALID_AWG31_CONFIG else VALID_AWG_CONFIG,
                    awgServers = if (url.contains("server_id=")) null else serverList,
                )
            }
        }

        val results = SubscriptionClient.fetchAwgGenerationsForTest(
            "https://deytt.space/sub/token",
            transport,
        )

        assertEquals(
            listOf(SubscriptionClient.AwgFetchState.AVAILABLE, SubscriptionClient.AwgFetchState.AVAILABLE),
            results.map(SubscriptionClient.AwgFetchResult::state),
        )
        assertEquals(listOf("15", "31"), results.map(SubscriptionClient.AwgFetchResult::version))
        assertEquals(listOf(7, 7), results.map { it.profiles.size })
    }

    @Test
    fun allAdvertisedAwgServersRemainAVisiblePartialFailure() {
        val result = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            FakeTransport(
                SubscriptionClient.SubscriptionHttpResponse(
                    200,
                    awgServers = "[{\"id\":\"nl\",\"label\":\"Нидерланды\"}]",
                ),
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
            ),
        )

        assertEquals(SubscriptionClient.AwgFetchState.PARTIAL_FAILURE, result.state)
        assertTrue(result.profiles.isEmpty())
        assertEquals(setOf("nl"), result.failedIds)
        assertTrue(result.warning.orEmpty().contains("серверы временно недоступны"))
        assertTrue(result.warning.orEmpty().contains("Доступных точек нет"))
        assertFalse(result.warning.orEmpty().contains("IP"))
    }

    @Test
    fun missingOptionalAwgEndpointIsExplicitAndNonDestructive() {
        val result = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            FakeTransport(SubscriptionClient.SubscriptionHttpResponse(404)),
        )

        assertEquals(SubscriptionClient.AwgFetchState.NOT_AVAILABLE, result.state)
        assertTrue(result.profiles.isEmpty())
    }

    @Test
    fun optional502DoesNotPretendThatOneServerWasMissing() {
        val result = SubscriptionClient.fetchAwgProfilesForTest(
            "https://deytt.space/sub/token",
            "amneziawg31",
            "31",
            FakeTransport(
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
                SubscriptionClient.SubscriptionHttpResponse(502),
            ),
        )

        assertEquals(SubscriptionClient.AwgFetchState.TRANSIENT_FAILURE, result.state)
        assertTrue(result.warning.orEmpty().contains("дополнительные профили"))
        assertFalse(result.warning.orEmpty().contains("1 сервер"))
    }

    @Test
    fun deviceSlotRejectionIsExplicitAndNeverRetried() {
        val transport = FakeTransport(SubscriptionClient.SubscriptionHttpResponse(
            409, body = """{"error":"app_device_limit_reached","device_limit":1}""",
        ))
        val error = runCatching {
            SubscriptionClient.requestForTest("https://deytt.space/sub/token", "application/json", true, transport)
        }.exceptionOrNull() as SubscriptionHttpFailure
        assertEquals("app_device_limit_reached", error.code)
        assertEquals(1, transport.calls.size)
        val message = SubscriptionErrorText.userMessage(error)
        assertTrue(message.contains("один слот на телефон"))
        assertTrue(message.contains("компьютерные подключения и happ используют отдельные слоты"))
        assertTrue(message.contains("выйдите из приложения на старом телефоне"))
        assertTrue(message.contains("не отключает устройство автоматически"))
    }

    @Test
    fun blockedDeviceIsNotMisreportedAsExpiredLink() {
        val error = runCatching {
            SubscriptionClient.requestForTest("https://deytt.space/sub/token", "application/json", true,
                FakeTransport(SubscriptionClient.SubscriptionHttpResponse(403, body = """{"error":"device_blocked"}""")))
        }.exceptionOrNull() as SubscriptionHttpFailure
        assertTrue(SubscriptionErrorText.userMessage(error).contains("заблокирован"))
    }

    @Test
    fun awgGenerationsAndServersFetchSequentially() {
        val active = java.util.concurrent.atomic.AtomicInteger()
        val maxActive = java.util.concurrent.atomic.AtomicInteger()
        val servers = """[{"id":"de","label":"Германия","short_label":"DE"},{"id":"fi","label":"Финляндия","short_label":"FI"}]"""
        val transport = object : SubscriptionClient.SubscriptionHttpTransport {
            override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
                val now = active.incrementAndGet()
                maxActive.accumulateAndGet(now, ::maxOf)
                try {
                    Thread.sleep(10)
                    val is31 = url.contains("format=amneziawg31")
                    return SubscriptionClient.SubscriptionHttpResponse(
                        200,
                        body = if (is31) VALID_AWG31_CONFIG else VALID_AWG_CONFIG,
                        awgServers = if (url.contains("server_id=")) null else servers,
                    )
                } finally {
                    active.decrementAndGet()
                }
            }
        }
        val results = SubscriptionClient.fetchAwgGenerationsForTest("https://deytt.space/sub/token", transport)
        assertEquals(1, maxActive.get())
        assertEquals(listOf(2, 2), results.map { it.profiles.size })
        assertTrue(results.all { it.state == SubscriptionClient.AwgFetchState.AVAILABLE })
    }

    @Test
    fun deadlineExceptionOnSingleAwgServerUsesTransientWarning() {
        val servers = """[{"id":"de","label":"Германия","short_label":"DE"},{"id":"fi","label":"Финляндия","short_label":"FI"}]"""
        val transport = object : SubscriptionClient.SubscriptionHttpTransport {
            override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
                if (url.contains("server_id=fi")) throw SubscriptionDeadlineException()
                return SubscriptionClient.SubscriptionHttpResponse(
                    200,
                    body = VALID_AWG31_CONFIG,
                    awgServers = if (url.contains("server_id=")) null else servers,
                )
            }
        }
        val result = SubscriptionClient.fetchAwgProfilesForTest("https://deytt.space/sub/token", "amneziawg31", "31", transport)
        assertEquals(SubscriptionClient.AwgFetchState.PARTIAL_FAILURE, result.state)
        assertEquals(listOf("awg31:de"), result.profiles.map(AwgProfile::id))
        assertTrue(result.warning.orEmpty().contains("временно не ответила"))
    }

    @Test
    fun expiredSessionDuringAwgFetchIsNotHiddenAsOptionalFailure() {
        val error = runCatching {
            SubscriptionClient.fetchAwgProfilesForTest("https://deytt.space/sub/token", "amneziawg31", "31",
                FakeTransport(SubscriptionClient.SubscriptionHttpResponse(401, body = """{"error":"session_expired"}""")))
        }.exceptionOrNull() as SubscriptionHttpFailure
        assertEquals("session_expired", error.code)
        assertTrue(SubscriptionErrorText.userMessage(error).contains("Войдите через Telegram снова"))
    }

    private class FakeTransport(vararg values: Any) : SubscriptionClient.SubscriptionHttpTransport {
        private val responses = ArrayDeque(values.toList())
        val calls = mutableListOf<Pair<String, String>>()

        override fun get(url: String, accept: String): SubscriptionClient.SubscriptionHttpResponse {
            calls += url to accept
            val next = if (responses.isEmpty()) error("fake transport exhausted") else responses.removeFirst()
            if (next is IOException) throw next
            return next as SubscriptionClient.SubscriptionHttpResponse
        }
    }

    private companion object {
        const val VALID_AWG_CONFIG = """
            [Interface]
            Address = 192.0.2.2/32
            DNS = 192.0.2.0
            PrivateKey = TFlmmEUC7V7VtiDYLKsbP5rySTKLIZq1yn8lMqK83wo=
            [Peer]
            AllowedIPs = 0.0.0.0/0, ::0/0
            Endpoint = awg.example.com:51820
            PersistentKeepalive = 25
            PublicKey = vBN7qyUTb5lJtWYJ8LhbPio1Z4RcyBPGnqFBGn6O6Qg=
        """

        const val VALID_AWG31_CONFIG = """
            [Interface]
            Address = 192.0.2.3/32
            DNS = 192.0.2.0
            PrivateKey = TFlmmEUC7V7VtiDYLKsbP5rySTKLIZq1yn8lMqK83wo=
            Jc = 1
            Jmin = 10
            Jmax = 20
            HeaderProtectionKey = TFlmmEUC7V7VtiDYLKsbP5rySTKLIZq1yn8lMqK83wo=
            RandomTrailers = on
            DisableCookies = off
            [Peer]
            AllowedIPs = 0.0.0.0/0, ::0/0
            Endpoint = awg.example.com:51823
            PersistentKeepalive = 25
            PublicKey = vBN7qyUTb5lJtWYJ8LhbPio1Z4RcyBPGnqFBGn6O6Qg=
        """
    }
}
