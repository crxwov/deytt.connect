(function () {
  "use strict";

  const root = document.querySelector(".network-atlas");
  const mainPanel = root.querySelector(".home-panel-shell");
  const compactPanel = root.querySelector(".home-compact");
  // Linux serves the desktop UI through AtlasLoopbackAssetHost.
  const linuxWebKit = location.hostname === "127.0.0.1" && /Linux/.test(navigator.platform);
  if (linuxWebKit) root.classList.add("linux-webkit");
  const DEFAULT_ZOOM = 0.85;
  const panelTiltStartZoom = 1;
  const panelTiltRampZoom = 0.25;
  const panelTiltMaxDegrees = 20;

  const strings = {
    "en": {
      "latency": "response", "speed": "speed", "measurement": "last route measurement",
      "globe": "interactive deytt route globe", "route": "route"
    },
    "ru": {
      "latency": "отклик", "speed": "скорость", "measurement": "последний замер маршрута",
      "globe": "интерактивный глобус маршрута deytt.", "route": "маршрут"
    }
  };
  let language = "ru";
  let compact = false;
  let immersive = false;
  let immersiveFromZoom = false;
  let automaticImmersiveDismissed = false;
  let reducedMotion = false;
  let zoomPresentationKey = "";
  let presentationLanguage = "";
  let entranceAnimations = [];
  let compactAnimation = null;
  let dockGeometryKey = "";
  let uptimeTimerId = 0;
  let uptimeStartMs = null;
  const systemReducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");

  function formatUptime(elapsedMs) {
    const totalSeconds = Math.max(0, Math.floor(elapsedMs / 1000));
    const hours = Math.floor(totalSeconds / 3600);
    const minutes = Math.floor((totalSeconds % 3600) / 60);
    const seconds = totalSeconds % 60;
    const pad = n => String(n).padStart(2, "0");
    return `${pad(hours)}:${pad(minutes)}:${pad(seconds)}`;
  }

  function renderUptime() {
    const row = root.querySelector("#home-uptime");
    const compactValue = root.querySelector("#compact-uptime");
    if (row) row.hidden = true;
    const duration = root.querySelector("#session-duration");
    duration.hidden = !uptimeStartMs;
    duration.textContent = uptimeStartMs ? formatUptime(Math.max(0, Date.now() - uptimeStartMs)) : "";
    if (compactValue) compactValue.hidden = true;
  }

  function syncUptimeTimer(start) {
    const next = document.documentElement.hasAttribute("data-material") && start > 0 ? start : null;
    if (next === uptimeStartMs) return;
    uptimeStartMs = next;
    if (uptimeTimerId) {
      window.clearInterval(uptimeTimerId);
      uptimeTimerId = 0;
    }
    renderUptime();
    if (next) uptimeTimerId = window.setInterval(renderUptime, 1000);
  }

  function homeEasing(fallback) {
    return getComputedStyle(root).getPropertyValue("--md-spatial").trim() || fallback;
  }

  function motionIsReduced() {
    return reducedMotion || systemReducedMotion.matches;
  }
  root.classList.toggle("reduce-motion", motionIsReduced());
  window.deyttMapRoute = "auto";
  window.deyttMapLanguage = language;
  window.deyttMapUserLocation = null;
  window.deyttMapEgressCountry = null;
  window.deyttMapActiveAutoRoute = null;
  window.deyttMapLocations = [];
  window.deyttMapTrafficActive = false;
  window.deyttMapHostActive = true;
  window.deyttMapReducedMotion = false;
  window.deyttHomePresentation = null;
  window.notifyHost = notifyHost;

  function notifyHost(message) {
    if (typeof window.invokeCSharpAction === "function") {
      try { window.invokeCSharpAction(message); return; } catch (_) { /* Host may be closing. */ }
    }
    if (window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === "function") {
      try { window.chrome.webview.postMessage(message); } catch (_) { /* Host may be closing. */ }
    }
  }

  function setCompact(next) {
    if (compact === next) return;
    compact = next;
    root.classList.toggle("is-zoomed", compact);
    if (window.deyttMapAtlas) window.deyttMapAtlas.resize();
    syncPanelMode();
  }

  function syncPanelMode() {
    root.classList.toggle("is-immersive", immersive);
    document.documentElement.classList.toggle("is-immersive", immersive);
    const compactVisible = compact || immersive;
    const wasCompactVisible = compactPanel.getAttribute("aria-hidden") === "false";
    const mainHidden = compactVisible || root.classList.contains("is-inspecting");
    mainPanel.setAttribute("aria-hidden", mainHidden ? "true" : "false");
    compactPanel.setAttribute("aria-hidden", compactVisible ? "false" : "true");
    compactPanel.toggleAttribute("inert", !compactVisible);
    mainPanel.toggleAttribute("inert", mainHidden);
    if (wasCompactVisible !== compactVisible) {
      entranceAnimations = entranceAnimations.filter(animation => {
        if (animation.effect?.target !== compactPanel) return true;
        animation.cancel();
        return false;
      });
      if (compactAnimation) compactAnimation.cancel();
      compactAnimation = null;
      if (compactVisible && !motionIsReduced() && window.deyttMapHostActive)
        compactAnimation = compactPanel.animate([
          { opacity: 0, translate: "0 12px" }, { opacity: 1, translate: "0 0" }
        ], { duration: 300, easing: homeEasing("cubic-bezier(.16,1,.3,1)") });
    }
    const exitButton = root.querySelector("#immersive-exit");
    if (exitButton) exitButton.hidden = !immersive;
  }

  function setImmersive(next) {
    const value = Boolean(next);
    if (immersive === value) return;
    immersive = value;
    syncPanelMode();
    if (immersive) root.querySelector("canvas[data-atlas-interactive]").focus({ preventScroll: true });
    requestAnimationFrame(function () {
      if (window.deyttMapAtlas) {
        window.deyttMapAtlas.resize();
        window.deyttMapAtlas.start();
      }
    });
  }

  function requestImmersive(next, automatic = false) {
    const zoom = window.deyttMapAtlas?.targetZoom || window.deyttMapAtlas?.zoom || 1;
    immersiveFromZoom = Boolean(next && automatic);
    if (!next && !automatic && zoom >= 2.12) automaticImmersiveDismissed = true;
    if (zoom < 1.66) automaticImmersiveDismissed = false;
    setImmersive(next);
    notifyHost(next ? "deytt:immersive:enter" : "deytt:immersive:exit");
  }

  function updateZoomPresentation() {
    const atlas = window.deyttMapAtlas;
    if (!atlas) return;
    const zoom = atlas.zoom || 1;
    // Traffic frames never change panel layout. Avoid repeated DOM geometry
    // reads and dataset writes at the monitor refresh rate.
    const key = [atlas.width, atlas.height, zoom.toFixed(4), compact, immersive, motionIsReduced(), language].join("|");
    if (zoomPresentationKey === key) return;
    zoomPresentationKey = key;
    if (document.documentElement.hasAttribute("data-material") && atlas.width >= 780) {
      root.style.setProperty("--panel-angle", "0deg");
      if (!compact && zoom >= 1.02) setCompact(true);
      else if (compact && zoom < .92) setCompact(false);
      return;
    }
    const wide = atlas.width >= 1180;
    const panelTilt = wide && !compact && !immersive && !motionIsReduced()
      ? Math.min(panelTiltMaxDegrees, Math.max(0,
          ((zoom - panelTiltStartZoom) / panelTiltRampZoom) * panelTiltMaxDegrees))
      : 0;
    const panelAngle = panelTilt > 0.005 ? `-${panelTilt.toFixed(2)}deg` : "0deg";
    if (root.style.getPropertyValue("--panel-angle") !== panelAngle)
      root.style.setProperty("--panel-angle", panelAngle);
    // Dock just before the growing globe reaches the readable panel content.
    // Wheel zoom changes only this scene; fullscreen is an explicit command.
    const geometryKey = [atlas.width, atlas.height, atlas.radius, language, presentationLanguage].join("|");
    if (!compact && wide && dockGeometryKey !== geometryKey) {
      dockGeometryKey = geometryKey;
      const scene = atlas.canvas.getBoundingClientRect();
      const copy = root.querySelector(".route-heading").getBoundingClientRect();
      const readableLeft = copy.left - scene.left;
      const contactZoom = Math.max(1.18, (readableLeft - atlas.width * .34 - 20) / Math.max(1, atlas.radius));
      root.dataset.dockZoom = Math.max(1.22, contactZoom * 1.06).toFixed(3);
    }
    const dockZoom = wide ? Number(root.dataset.dockZoom || 1.62) : atlas.width >= 780 ? .98 : 1.62;
    if (!compact && zoom >= dockZoom) setCompact(true);
    else if (compact && zoom < dockZoom / 1.12) setCompact(false);
  }

  function setAction(button, label, action, enabled, tone) {
    const labelTarget = button.querySelector("[data-action-label]") || button;
    labelTarget.textContent = label || "";
    button.dataset.action = action || "";
    button.disabled = !enabled;
    button.dataset.tone = tone || "normal";
    const accessibleLabel = action === "home-disconnect"
      ? (language === "en" ? "disconnect vpn" : "отключить vpn")
      : action === "home-cancel"
        ? (language === "en" ? "cancel connection" : "отменить подключение")
        : label || "";
    button.setAttribute("aria-label", accessibleLabel);
    button.title = accessibleLabel;
    if (button.id === "home-action") updateActionText();
  }

  const desktop = matchMedia("(min-width:780px)");
  function updateActionText() {
    const state = window.deyttHomePresentation;
    if (!state || state.action !== "home-disconnect" || state.statusTone !== "good") return;
    const page = document.documentElement;
    const showStatus = desktop.matches && page.hasAttribute("data-material");
    root.querySelector("#home-action [data-action-label]").textContent = showStatus
      ? (language === "en" ? "disconnect" : "отключить") : state.actionLabel;
  }
  desktop.addEventListener("change",updateActionText);

  function routeFlag(code) {
    const normalized = String(code || "").toUpperCase();
    return /^(PL|NL|DE|RU|FI|IT|US|CA|RU-DE|EU)$/.test(normalized) ? normalized : "";
  }

  function setRouteLabel(prefix, state) {
    const flag = root.querySelector("#" + prefix + "flag");
    const country = root.querySelector("#" + prefix + "country");
    const city = root.querySelector("#" + prefix + "city");
    const protocol = root.querySelector("#" + prefix + "protocol");
    const subtitle = root.querySelector("#" + prefix + "route-subtitle");
    const countryCode = (state.countryCode || "").toLowerCase();
    const rawProto = (state.protocol || "").toLowerCase().replace(/^\.\//, "");
    const isLocalBypass = countryCode === "local" || rawProto === "zapret" || state.country === "запрет" || state.country === "zapret";
    const isAuto = !isLocalBypass && (!countryCode || countryCode === "auto");

    if (flag) {
      if (isLocalBypass) {
        const shieldStroke = state.statusTone === "good" ? "#34D399" : "#38BDF8";
        flag.innerHTML = `<svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="${shieldStroke}" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3l7 3v5c0 5-3 8.5-7 10-4-1.5-7-5-7-10V6l7-3z"/><path d="M9.5 12.5l1.7 1.7 3.3-3.7"/></svg>`;
        flag.dataset.country = "local";
        flag.classList.remove("is-generic");
      } else if (isAuto) {
        flag.innerHTML = '<svg viewBox="0 0 24 24" width="22" height="22" fill="none"><circle cx="12" cy="12" r="9.5" stroke="#38BDF8" stroke-width="1.8"/><circle cx="12" cy="12" r="5" stroke="#38BDF8" stroke-width="1.4" opacity="0.6"/><circle cx="12" cy="12" r="2" fill="#38BDF8"/></svg>';
        flag.dataset.country = "auto";
        flag.classList.remove("is-generic");
      } else {
        const code = routeFlag(state.countryCode);
        flag.dataset.country = code;
        flag.classList.toggle("is-generic", !code);
        if (code && typeof window.getFlagSvg === "function") {
          flag.innerHTML = window.getFlagSvg(code, 44, 30);
        } else if (code) {
          flag.textContent = code;
        } else {
          flag.textContent = "✦";
        }
      }
      flag.setAttribute("aria-label", isLocalBypass ? "zapret" : isAuto ? "auto" : (state.countryCode || ""));
    }

    if (isLocalBypass) {
      if (city) city.textContent = state.country || (language === "en" ? "zapret" : "запрет");
      if (country) {
        country.textContent = "";
        country.hidden = true;
      }
      if (protocol) {
        protocol.textContent = "./zapret";
        protocol.hidden = false;
      }
      if (subtitle) {
        subtitle.hidden = false;
        const baseCity = state.city || (language === "en" ? "local dpi bypass · keeps ip" : "локальный обход dpi · без смены ip");
        subtitle.textContent = state.measurementLabel ? `${baseCity} · ${state.measurementLabel}` : baseCity;
      }
    } else if (isAuto) {
      const subText = (state.city && state.city.toLowerCase() !== "auto-select")
        ? state.city
        : document.documentElement.hasAttribute("data-material")
          ? (language === "en" ? "fastest route" : "быстрый маршрут")
          : (language === "en" ? "picks the fastest european exit" : "выбирает самый быстрый европейский выход");
      if (city) city.textContent = "auto-select";
      if (country) {
        country.textContent = "";
        country.hidden = true;
      }
      if (protocol) {
        protocol.textContent = "";
        protocol.hidden = true;
      }
      if (subtitle) {
        subtitle.hidden = false;
        subtitle.innerHTML = '<span class="route-accent-tag">auto</span> <span style="opacity:0.4;">·</span> <span></span>';
        subtitle.lastElementChild.textContent = subText;
      }
    } else if (countryCode && rawProto) {
      const isAutoActive = state.country === "автоподбор" || state.country === "auto-select";
      if (country) {
        country.textContent = "";
        country.hidden = true;
      }
      if (protocol) {
        protocol.textContent = prefix === "home-" && document.documentElement.hasAttribute("data-material")
          ? `${isAutoActive || !state.country ? countryCode : state.country} · ${rawProto}`
          : `${countryCode}./${rawProto}`;
        protocol.hidden = false;
      }
      if (city) city.textContent = state.city || (prefix === "compact-" ? state.country : "") || "";
      if (subtitle) {
        if (isAutoActive) {
          subtitle.hidden = false;
          subtitle.innerHTML = `<span class="route-accent-tag">auto</span> <span style="opacity:0.4;">·</span> <span>${language === "en" ? "auto-select active exit" : "активный выход автоподбора"}</span>`;
        } else {
          subtitle.hidden = true;
        }
      }
    } else {
      if (country) {
        country.textContent = state.country || "";
        country.hidden = !state.country;
      }
      if (protocol) {
        protocol.textContent = state.protocol || "";
        protocol.hidden = !state.protocol;
      }
      if (city) city.textContent = state.city || (prefix === "compact-" ? state.country : "") || "";
      if (subtitle) {
        subtitle.hidden = Boolean(state.country || state.protocol || (countryCode && rawProto));
      }
    }
  }

  function applyHomePresentation(state) {
    if (state && typeof state === "object") window.dispatchEvent(new CustomEvent("deytt:home-presentation", { detail: state }));
    if (!state || typeof state !== "object") return;
    const previous = window.deyttHomePresentation;
    if (previous && presentationLanguage === language && JSON.stringify(previous) === JSON.stringify(state)) return;
    presentationLanguage = language;
    if (!previous || previous.country !== state.country || previous.city !== state.city || previous.protocol !== state.protocol)
      zoomPresentationKey = "";
    window.deyttHomePresentation = state;
    window.dispatchEvent(new Event("connection-presentation"));
    root.dataset.connectionTone = state.statusTone || "normal";
    root.classList.toggle("is-selecting", state.statusTone === "warn" && state.countryCode === "");
    if (window.deyttMapAtlas) {
      const selecting = root.classList.contains("is-selecting");
      if (window.deyttMapAtlas.autoSelecting !== selecting || previous?.city !== state.city ||
          previous?.country !== state.country || previous?.countryCode !== state.countryCode)
        window.deyttMapAtlas.overlayDirty = true;
      window.deyttMapAtlas.autoSelecting = selecting;
      window.deyttMapAtlas.start();
    }
    const status = root.querySelector("#home-status");
    const error = root.querySelector("#home-error");
    const note = root.querySelector("#home-measurement-note");
    const latency = root.querySelector("#home-latency");
    const speed = root.querySelector("#home-speed");
    const compactStatus = root.querySelector("#compact-status");
    const compactStatusLine = root.querySelector(".compact-status-line");
    const latencyMetric = latency.parentElement;
    const speedMetric = speed.parentElement;
    const statusBadge = root.querySelector("#home-status-badge");
    if (statusBadge) { statusBadge.style.display = "none"; statusBadge.classList.toggle("is-connected", state.statusTone === "good"); }
    if (status) {
      status.textContent = state.status || "";
      status.dataset.tone = state.statusTone || "normal";
      status.dataset.fit = Array.from(state.status || "").length <= 15 ? "true" : "false";
      if (previous && previous.status !== state.status && !motionIsReduced()) {
        status.getAnimations().forEach(animation => animation.cancel());
        status.animate([{ opacity: .35, transform: "translateY(4px)" }, { opacity: 1, transform: "translateY(0)" }],
          { duration: 340, easing: homeEasing("cubic-bezier(.23,1,.32,1)") });
      }
    }
    if (compactStatus) {
      compactStatus.textContent = state.status || "";
      compactStatus.dataset.tone = state.statusTone || "normal";
    }
    if (compactStatusLine) compactStatusLine.dataset.tone = state.statusTone || "normal";
    if (error) {
      error.textContent = state.message || "";
      error.hidden = !state.message;
    }
    const compactError = root.querySelector("#compact-error");
    if (compactError) {
      compactError.textContent = state.message || "";
      compactError.hidden = state.statusTone !== "error" || !state.message;
    }
    setRouteLabel("home-", state);
    setRouteLabel("compact-", state);
    setAction(root.querySelector("#home-action"), state.actionLabel, state.action, state.actionEnabled, state.actionTone);
    setAction(root.querySelector("#compact-action"), state.actionLabel, state.action, state.actionEnabled, state.actionTone);
    root.querySelectorAll("[data-action-status]").forEach(el => {
      el.hidden = state.statusTone !== "good";
      el.textContent = language === "en" ? "connected" : "подключено";
    });
    syncUptimeTimer(state.statusTone === "good" ? state.connectedAtUnixMs : null);
    // Значение важнее статуса подключения: измеренные данные остаются на экране
    // до перезамера, спиннер — только когда измерять ещё нечего.
    const hasLatencyValue = state.latency != null && state.latency !== "" && state.latency !== "—" && state.latency !== "…";
    const hasSpeedValue = state.speed != null && state.speed !== "" && state.speed !== "—" && state.speed !== "…";
    const latencyUnit = root.querySelector("#home-latency-unit");
    if (latency) {
      latency.setAttribute("aria-busy", String(state.latency === "…"));
      latency.title = state.latencyError || "";
      if (hasLatencyValue) {
        latency.classList.remove("is-empty");
        latency.textContent = state.latency + " " + (language === "en" ? "ms" : "мс");
        if (latencyUnit) latencyUnit.hidden = true;
      } else if (state.latency === "…") {
        latency.classList.add("is-empty");
        window.showMetricSpinner(latency, 24);
        if (latencyUnit) latencyUnit.hidden = true;
      } else {
        latency.classList.remove("is-empty");
        latency.textContent = state.latencyError || "—";
        if (latencyUnit) latencyUnit.hidden = true;
      }
    }
    const speedUnit = root.querySelector("#home-speed-unit");
    if (speed) {
      speed.setAttribute("aria-busy", String(state.speed === "…"));
      speed.title = state.speedError || "";
      if (hasSpeedValue) {
        speed.classList.remove("is-empty");
        speed.textContent = state.speed + " " + (language === "en" ? "Mbps" : "мбит/с");
        if (speedUnit) speedUnit.hidden = true;
      } else if (state.speed === "…") {
        speed.classList.add("is-empty");
        window.showMetricSpinner(speed, 24);
        if (speedUnit) speedUnit.hidden = true;
      } else {
        speed.classList.remove("is-empty");
        speed.textContent = state.speedError || "—";
        if (speedUnit) speedUnit.hidden = true;
      }
    }
    const homeRouteSubtitle = root.querySelector("#home-route-subtitle");
    const isAutoRoute = state.country === "автоподбор" || state.country === "auto-select" || state.country === "auto";
    const isZapretRoute = state.protocol === "./zapret" || state.country === "запрет" || state.country === "zapret";
    if (homeRouteSubtitle && (!isAutoRoute || state.statusTone === "error")) {
      if (state.message && !document.documentElement.hasAttribute("data-material")) homeRouteSubtitle.textContent = state.message;
      else if (state.statusTone === "good" && !isZapretRoute) homeRouteSubtitle.textContent = language === "en" ? "secure tunnel active" : "защищенный туннель активен";
    }
    root.querySelector("#compact-latency").textContent = (hasLatencyValue ? state.latency + " " + (language === "en" ? "ms" : "мс") : state.latencyError || "—");
    root.querySelector("#compact-speed").textContent = (hasSpeedValue ? state.speed + " " + (language === "en" ? "mbit/s" : "мбит/с") : state.speedError || "—");
    latencyMetric.dataset.tone = state.latencyTone || "normal";
    speedMetric.dataset.tone = state.speedTone || "normal";
    if (note) {
      note.textContent = "";
      note.hidden = true;
    }
    const measure = root.querySelector("#home-measure");
    if (measure) {
      const label = state.measurementActionLabel || (language === "en" ? "refresh measurement" : "обновить замеры");
      measure.innerHTML = `<svg viewBox="0 0 24 24" width="14" height="14" stroke="currentColor" fill="none" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M23 4v6h-6M1 20v-6h6M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"/></svg><span>${label}</span>`;
      measure.disabled = state.measurementEnabled === false;
    }
    const summary = root.querySelector("#home-route-description");
    if (summary) summary.textContent = [state.country, state.city, state.protocol].filter(Boolean).join(" · ");
    const canvas = root.querySelector("canvas[data-atlas-interactive]");
    if (canvas) canvas.setAttribute("aria-label", strings[language].globe + " " + [state.country, state.city].filter(Boolean).join(" · "));
    if (previous && !motionIsReduced()) {
      if (document.documentElement.hasAttribute("data-material")) {
        const spring = getComputedStyle(root).getPropertyValue("--md-fast-spatial").trim() || "ease-out";
        const pop = (el, from, duration, easing = spring) => el?.animate(
          [from, { opacity: 1, transform: "none" }], {duration, easing});
        if (previous.actionTone !== state.actionTone || previous.actionLabel !== state.actionLabel) {
          const button = root.querySelector("#home-action");
          pop(button.querySelector("[data-action-label]"), {opacity:.35,transform:"translateY(3px)"},260);

        }
        if (previous.country !== state.country || previous.city !== state.city || previous.protocol !== state.protocol) {
          pop(root.querySelector("#home-flag"), {transform:"rotate(-10deg) scale(.72)"},360);
          pop(root.querySelector("#home-city"), {opacity:.35, transform:"translateY(6px)"},320);
        }
        for (const [key,element] of [["latency",latency],["speed",speed]]) {
          if (previous[key] !== state[key] && state[key] && !["…","—"].includes(state[key]))
            pop(element,{opacity:.25,transform:"translateY(8px) scale(.86)"},320);
        }
        return;
      }
      const reveal = function (element, distance = 0) {
        if (!element) return;
        element.getAnimations().forEach(animation => animation.cancel());
        element.animate([{ opacity: .45, transform: "translateY(" + distance + "px)" },
          { opacity: 1, transform: "translateY(0)" }],
          { duration: 420, easing: "cubic-bezier(.2,.8,.2,1)" });
      };
      if (previous.country !== state.country || previous.city !== state.city || previous.protocol !== state.protocol)
        reveal(root.querySelector(".route-heading"), 14);
      if (previous.latency !== state.latency) reveal(latency);
      if (previous.speed !== state.speed) reveal(speed);
      if (state.message && previous.message !== state.message) reveal(error, 3);
    }
  }

  let appliedLanguage;
  function setLanguage(value) {
    const next = value === "en" ? "en" : "ru";
    if (appliedLanguage === next && document.documentElement.lang === next) return;
    appliedLanguage = language = next;
    document.documentElement.lang = language;
    document.documentElement.dataset.theme = document.documentElement.dataset.theme || "dark";
    root.querySelector("#latency-label").textContent = strings[language].latency;
    root.querySelector("#speed-label").textContent = strings[language].speed;
    root.querySelector("#compact-latency-label").textContent = strings[language].latency;
    root.querySelector("#compact-speed-label").textContent = strings[language].speed;
    root.querySelector("#compact-uptime-label").textContent = language === "en" ? "online" : "в сети";
    root.querySelector("#home-latency-unit").textContent = language === "en" ? "ms" : "мс";
    root.querySelector("#home-speed-unit").textContent = language === "en" ? "mbit/s" : "мбит/с";
    ["upload", "download", "control"].forEach((id, index) => {
      root.querySelector("[data-legend-" + id + "]").textContent = language === "en"
        ? ["outbound data", "return traffic", "service traffic"][index]
        : ["исходящие данные", "ответный трафик", "служебный трафик"][index];
    });
    const canvas = root.querySelector("canvas[data-atlas-interactive]");
    if (canvas) canvas.setAttribute("aria-label", strings[language].globe);
    if (window.deyttHomePresentation) applyHomePresentation(window.deyttHomePresentation);
    renderUptime();
    const atlas = window.deyttMapAtlas;
    if (atlas) atlas.setLanguage(language);
    if (typeof window.deyttApplyPageTranslations === "function")
      window.deyttApplyPageTranslations(language);
  }

  window.deyttMapNodeTapped = function () { /* Disabled: globe clicks do not change borders/routes */ };
  window.deyttSetMapRoute = function (route) {
    window.deyttMapRoute = route;
    const atlas = window.deyttMapAtlas;
    if (atlas) {
      atlas.setRoute(route, false);
      atlas.showcaseFocused = route !== "auto";
      atlas.start();
    }
  };
  window.deyttSetMapLanguage = setLanguage;
  window.deyttSetMapImmersive = setImmersive;
  window.deyttSetMapTheme = function (theme, material) {
    const next = theme === "legacy" || theme === "light" ? theme : "dark";
    const root = document.documentElement;
    material = Boolean(material);
    const materialPaletteActive = root.dataset.atlasMaterialPalette === "true";
    if (root.dataset.appTheme === next && root.hasAttribute("data-material") === material && materialPaletteActive === material) return;
    root.toggleAttribute("data-material", material);
    if (material) root.dataset.atlasMaterialPalette = "true";
    else delete root.dataset.atlasMaterialPalette;
    if (window.deyttHomePresentation) setRouteLabel("home-", window.deyttHomePresentation);
    updateActionText();
    mainPanel.querySelector("#home-switch-route").hidden = !material;
    syncUptimeTimer(window.deyttHomePresentation?.statusTone === "good" ? window.deyttHomePresentation.connectedAtUnixMs : null);
    zoomPresentationKey = "";
    window.deyttMapAtlas?.resize();
    updateZoomPresentation();
    document.getElementById("interface-style").value = material ? "material" : "classic";
    document.getElementById("interface-theme").value = next === "light" ? "light" : "dark";
    window.deyttSyncAppearanceControls?.(material, next === "light" ? "light" : "dark");
    document.documentElement.dataset.appTheme = next;
    document.documentElement.dataset.theme = next === "light" ? "light" : "dark";
    const picker = document.getElementById("experiment-theme");
    if (picker) picker.value = next;
    window.renderAtlasBackground?.();
    if (window.deyttMapAtlas) {
      window.deyttMapAtlas.markMapDirty();
      window.deyttMapAtlas.start();
    }
  };
  window.applyAtlasHomePresentation = applyHomePresentation;
  window.deyttSetHomePresentation = applyHomePresentation;
  window.deyttReplayHomeEntrance = function () {
    entranceAnimations.forEach(animation => animation.cancel());
    entranceAnimations = [];
    if (compactAnimation) compactAnimation.cancel();
    compactAnimation = null;
    if (motionIsReduced() || !window.deyttMapHostActive) return;
    const reveal = (selector, offset, delay, duration = 500) => {
      const element = root.querySelector(selector);
      if (!element) return;
      entranceAnimations.push(element.animate([
        { opacity: 0, translate: "0 " + offset + "px" },
        { opacity: 1, translate: "0 0" }
      ], { duration, delay, easing: homeEasing("cubic-bezier(.16,1,.3,1)"), fill: "backwards" }));
    };
    reveal(".network-atlas__canvas-wrap", 0, 0, 620);
    reveal(".route-heading", 20, 60);
    reveal(".home-action", 16, 140);
    reveal(".home-metrics", 14, 220);
    if (compactPanel.getAttribute("aria-hidden") === "false") reveal(".home-compact", 14, 100);
  };
  window.deyttSetMapHostActive = function (active) {
    const next = Boolean(active), changed = window.deyttMapHostActive !== next;
    window.deyttMapHostActive = next;
    root.dataset.hostActive = String(next);
    if (window.deyttMapAtlas) window.deyttMapAtlas.setHostActive(next && !root.classList.contains("is-blurred"));
    if (!next) {
      entranceAnimations.forEach(animation => animation.cancel());
      entranceAnimations = [];
      if (compactAnimation) compactAnimation.cancel();
      compactAnimation = null;
    } else if (changed) {
      zoomPresentationKey = "";
      requestAnimationFrame(() => { window.deyttMapAtlas?.resize(); window.deyttReplayHomeEntrance(); });
    }
  };
  window.deyttResumeMap = function () {
    window.deyttSetMapHostActive(true);
    if (window.deyttMapAtlas && !root.classList.contains("is-blurred")) window.deyttMapAtlas.resumeHost();
  };
  systemReducedMotion.addEventListener("change", () => {
    root.classList.toggle("reduce-motion", motionIsReduced());
    if (compactAnimation) compactAnimation.cancel();
    compactAnimation = null;
    zoomPresentationKey = "";
    window.deyttReplayHomeEntrance();
    window.deyttMapAtlas?.markMapDirty();
    window.deyttMapAtlas?.start();
  });
  window.deyttSetMapEgressCountry = function (countryCode) {
    window.deyttMapEgressCountry = countryCode || null;
    if (window.deyttMapAtlas) window.deyttMapAtlas.setAutoExitCountry(window.deyttMapEgressCountry);
  };
  window.deyttSetMapActiveAutoRoute = function (routeKey) {
    window.deyttMapActiveAutoRoute = routeKey || null;
    if (window.deyttMapAtlas) window.deyttMapAtlas.setActiveAutoRoute(window.deyttMapActiveAutoRoute);
  };
  window.deyttSetMapTrafficActive = function (active) {
    window.deyttMapTrafficActive = Boolean(active);
    root.classList.toggle("has-traffic", window.deyttMapTrafficActive);
    if (window.deyttMapAtlas) window.deyttMapAtlas.setTrafficActive(window.deyttMapTrafficActive);
  };
  window.deyttSetMapReducedMotion = function (enabled) {
    if (reducedMotion === Boolean(enabled)) return;
    reducedMotion = Boolean(enabled);
    window.deyttMapReducedMotion = reducedMotion;
    root.classList.toggle("reduce-motion", motionIsReduced());
    if (motionIsReduced()) {
      entranceAnimations.forEach(animation => animation.cancel());
      entranceAnimations = [];
      if (compactAnimation) compactAnimation.cancel();
      compactAnimation = null;
    }
    if (window.deyttMapAtlas) {
      window.deyttMapAtlas.markMapDirty();
      window.deyttMapAtlas.reducedMotion = { get matches() { return motionIsReduced(); } };
      if (motionIsReduced()) window.deyttMapAtlas.velocityLon = 0;
      window.deyttMapAtlas.start();
    }
    updateZoomPresentation();
  };
  window.deyttMapRouteHops = [];
  window.deyttSetMapLocations = function (locations) {
    window.deyttMapLocations = Array.isArray(locations) ? locations : [];
    if (window.deyttMapAtlas) window.deyttMapAtlas.setAvailableLocations(window.deyttMapLocations);
  };
  window.deyttSetMapRouteHops = function (hops) {
    window.deyttMapRouteHops = Array.isArray(hops) ? hops : [];
    if (window.deyttMapAtlas) window.deyttMapAtlas.setRouteHops(window.deyttMapRouteHops);
  };
  window.deyttSetMapUserLocation = function (latitude, longitude, details) {
    window.deyttMapUserLocation = { latitude: latitude, longitude: longitude, details: details || {} };
    if (window.deyttMapAtlas) window.deyttMapAtlas.setUserLocation(latitude, longitude, details || {});
  };
  window.deyttClearMapUserLocation = function () {
    window.deyttMapUserLocation = null;
    if (window.deyttMapAtlas) window.deyttMapAtlas.setUserLocation(null, null, {});
  };
  window.deyttZoomMap = function (factor) {
    const atlas = window.deyttMapAtlas;
    if (!atlas) return;
    atlas.targetZoom = Math.max(.85, Math.min(4.8, atlas.targetZoom * Number(factor || 1)));
    atlas.markMapDirty();
    atlas.start();
    updateZoomPresentation();
  };
  window.deyttResetMapView = function () {
    const atlas = window.deyttMapAtlas;
    if (!atlas) return;
    atlas.targetLon = 15;
    atlas.targetLat = 50;
    atlas.targetZoom = DEFAULT_ZOOM;
    atlas.velocityLon = atlas.velocityLat = 0;
    atlas.markMapDirty();
    atlas.start();
    updateZoomPresentation();
  };

  root.querySelector("#home-action")?.addEventListener("click", function () {
    if (!this.disabled) notifyHost(this.dataset.action);
  });
  root.querySelector("#home-measure")?.addEventListener("click", function () {
    if (!this.disabled && document.documentElement.hasAttribute("data-material") && !motionIsReduced())
      this.querySelector("svg")?.animate([{rotate:"0deg"},{rotate:"360deg"}],{duration:380,easing:homeEasing("ease-out")});
    if (!this.disabled) notifyHost("home-measure");
  });
  root.querySelector("#compact-action")?.addEventListener("click", function () {
    if (!this.disabled) notifyHost(this.dataset.action);
  });
  root.querySelector("#immersive-exit")?.addEventListener("click", function () {
    requestImmersive(false);
  });
  document.addEventListener("keydown", function (event) {
    if (event.key === "Escape" && window.deyttMapAtlas?.inspectingStream != null) {
      event.preventDefault();
      window.deyttMapAtlas.resumeTraffic();
      return;
    }
    if (event.isComposing || event.repeat) return;
    const target = event.target;
    if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) return;
    if (event.key === "Escape" && immersive) {
      event.preventDefault();
      requestImmersive(false);
      return;
    }
    if (event.code !== "Space" && event.key !== " ") return;
    if (root.classList.contains("is-blurred")) return;
    if (target && target.closest && target.closest("button, summary, a, [role='button'], [data-action]")) return;
    event.preventDefault();
    requestImmersive(!immersive);
  });
  root.querySelectorAll("[data-zoom]").forEach(button => button.addEventListener("click", function () {
    if (this.dataset.zoom === "in") window.deyttZoomMap(1.18);
    else if (this.dataset.zoom === "out") window.deyttZoomMap(1 / 1.18);
    else window.deyttResetMapView();
  }));
  root.querySelectorAll("[data-flow]").forEach(button => button.addEventListener("click", function () {
    const atlas = window.deyttMapAtlas;
    const line = atlas?.routeHitSegments.find(segment => segment.stream.id === this.dataset.flow);
    if (line) atlas.showTrafficInspector(line);
  }));

  const windowsProfile = new URLSearchParams(window.location.search).get("profile") === "windows";
  if (windowsProfile) document.documentElement.dataset.atlasProfile = "windows";
  const handleMotionPreferenceChange = function () {
    root.classList.toggle("reduce-motion", motionIsReduced());
    if (motionIsReduced() && window.deyttMapAtlas) window.deyttMapAtlas.velocityLon = 0;
    updateZoomPresentation();
    if (window.deyttMapAtlas) window.deyttMapAtlas.start();
  };
  if (typeof systemReducedMotion.addEventListener === "function")
    systemReducedMotion.addEventListener("change", handleMotionPreferenceChange);
  else if (typeof systemReducedMotion.addListener === "function")
    systemReducedMotion.addListener(handleMotionPreferenceChange);
  window.DeyttAtlas.create(root, {
    variant: "showcase",
    route: "auto",
    topologyUrl: "world-land.json",
    selectOnTap: false,
    wheelZoomOnly: true,
    initialZoom: DEFAULT_ZOOM,
    initialLon: 15,
    initialLat: 50,
    pixelRatioFloor: 1.25,
    pixelRatioCap: 1.5,
    interactionPixelRatio: 1.25,
    stableGeography: true,
    labelScale: 1.2,
    landDepth: true,
    // Keep Windows coastlines flat and crisp without the artificial offset
    // shadow beneath each country; sphere lighting supplies the depth.
    softLandShadow: false,
    labelFontFamily: '"Inter Tight", "Segoe UI", sans-serif',
    // Route metadata updates preserve the one-step-out default framing.
    routeFocusMinZoom: DEFAULT_ZOOM,
    routeFocusMaxZoom: DEFAULT_ZOOM,
    routeFocusSingleZoom: DEFAULT_ZOOM,
    routeFocusFill: .34,
    routeFocusScale: 1,
    routeFocusLatitudeOffset: 12
  }).then(function (atlas) {
    window.deyttMapAtlas = atlas;
    atlas.variant = "windows-home";
    if (root.classList.contains("is-blurred")) atlas.setHostActive(false);
    const originalStart = atlas.start.bind(atlas);
    let lastZoomPres = -1;
    atlas.start = function () {
      this.targetZoom = Math.max(.85, Math.min(4.8, this.targetZoom));
      originalStart();
      if (Math.abs((this.zoom || 1) - lastZoomPres) > 0.005) {
        lastZoomPres = this.zoom || 1;
        updateZoomPresentation();
      }
    };
    if (!windowsProfile) atlas.colors = function () {
      const dark = document.documentElement.dataset.theme !== "light";
      return dark ? {
        sphereLight: "#34465B", sphereMid: "#243345", sphereShade: "#111B29",
        sphereEdge: "rgba(80,100,130,.22)", atmosphere: "rgba(0,0,0,0)", atmosphereSoft: "rgba(0,0,0,0)", rimLight: "rgba(0,0,0,0)",
        grid: null, land: "rgba(118,140,164,.93)", landDim: "rgba(96,114,135,.92)", landHot: "#71869E",
        landHighlight: "rgba(194,216,240,.29)", landRelief: "rgba(18,29,43,.74)", landLow: "rgba(80,98,119,.96)",
        border: "#AAB8C9", borderAlpha: .38, borderWidth: .8, borderHot: "#39E8BD", borderGlow: "rgba(57,232,189,.24)", route: "#FFBD32", routeHot: "#FFC857",
        download: "#FFBD32", downloadHot: "#FFE08A", upload: "#39E8BD", uploadHot: "#90F4DA",
        control: "#B897FF", controlHot: "#D9C9FF",
        node: "#F2F5FC", nodeCore: "#39E8BD", label: "#E6ECF5", labelMuted: "#A3B0C2", labelBg: "rgba(15,23,35,.88)", labelLeader: "#A3B0C2", labelBorder: "rgba(163,176,194,.16)"
      } : {
        sphereLight: "#D2E5F8", sphereMid: "#BFDBF4", sphereShade: "#A9CFEF",
        sphereEdge: "rgba(89,131,173,.58)", atmosphere: "rgba(0,0,0,0)", atmosphereSoft: "rgba(0,0,0,0)", rimLight: "rgba(0,0,0,0)",
        grid: null, land: "#1299DC", landDim: "#0D86C7", landHot: "#22A6ED", landAlpha: 1,
        landHighlight: "#22A6ED", landRelief: "rgba(18,55,95,.22)", landLow: "#0974AC",
        border: "#BAE6FD", borderAlpha: .60, borderWidth: .8, borderHot: "#10A889", borderGlow: "rgba(16,168,137,.22)", route: "#D99000", routeHot: "#F0A900",
        download: "#B77700", downloadHot: "#FFC857", upload: "#098F78", uploadHot: "#79D6C1",
        control: "#8057C8", controlHot: "#B49BEA",
        node: "#FFFFFF", nodeCore: "#123A67", label: "#1B2938", labelMuted: "#4D6175", labelBg: "rgba(242,246,249,.96)", labelLeader: "#354B60", labelBorder: "rgba(53,75,96,.22)"
      };
    };
    atlas.reducedMotion = { get matches() { return reducedMotion || systemReducedMotion.matches; } };
    atlas.targetZoom = atlas.zoom = DEFAULT_ZOOM;
    atlas.setLanguage(language);
    atlas.setTrafficActive(window.deyttMapTrafficActive);
    if (window.deyttMapLocations.length) atlas.setAvailableLocations(window.deyttMapLocations);
    if (window.deyttMapRouteHops.length) atlas.setRouteHops(window.deyttMapRouteHops);
    if (window.deyttMapUserLocation) {
      const location = window.deyttMapUserLocation;
      atlas.setUserLocation(location.latitude, location.longitude, location.details);
    }
    atlas.start();
    updateZoomPresentation();
    window.deyttReplayHomeEntrance();
    notifyHost("atlas-ready");
  }).catch(function () {
    const status = root.querySelector("[data-atlas-status]");
    if (status) status.textContent = language === "en" ? "globe is temporarily unavailable" : "глобус временно недоступен";
    notifyHost("atlas-error");
  });
}());
