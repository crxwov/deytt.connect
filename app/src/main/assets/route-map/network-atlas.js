(function () {
  "use strict";

  const DEG = Math.PI / 180;
  const TAU = Math.PI * 2;
  const MAX_ZOOM = 32;
  const SAVE_DATA_PIXEL_RATIO_CAP = 1.5;
  const MOBILE_PIXEL_RATIO_CAP = 3;
  const DESKTOP_PIXEL_RATIO_CAP = 2.25;
  const ANDROID_GEOGRAPHY_PIXEL_RATIO_CAP = 1.5;
  const ZOOM_EASE_MS = 120;
  const PAN_EASE_MS = 120;
  const NODE_TAP_CORE_RADIUS = 12;
  const LOCATION_ORDER = ["moscow", "spb"];
  const COUNTRY_ACCENTS = { nl: "#7AC6FF", de: "#F4C681", fi: "#86E4D4", ru: "#CFB4F7", spb: "#CFB4F7", it: "#F39D9C", pl: "#82E0AA", us: "#9CC4FF", ca: "#F6A6B2" };
  const CONNECTED_LABEL_SIDE_PENALTY = 10000;
  const LABEL_OFFSETS = {
    pl: { x: -22, y: -38, align: "right" },
    nl: { x: -24, y: -42, align: "right" },
    de: { x: -24, y: 54, align: "right" },
    fi: { x: -22, y: -38, align: "right" },
    it: { x: -24, y: 52, align: "right" },
    ru: { x: 20, y: -84, align: "left" },
    spb: { x: 18, y: -32, align: "left" },
    us: { x: 22, y: -36, align: "left" },
    ca: { x: 22, y: -36, align: "left" },
    user: { x: 22, y: -38, align: "left" }
  };
  const COMPACT_LABEL_OFFSETS = {
    pl: { x: -20, y: -38, align: "right" },
    nl: { x: -20, y: -42, align: "right" },
    de: { x: -20, y: 56, align: "right" },
    fi: { x: -20, y: -38, align: "right" },
    it: { x: -22, y: 54, align: "right" },
    ru: { x: 18, y: -84, align: "left" },
    spb: { x: 18, y: -32, align: "left" },
    us: { x: 20, y: -36, align: "left" },
    ca: { x: 20, y: -36, align: "left" },
    user: { x: 18, y: 50, align: "left" }
  };
  const LOCATIONS = {
    moscow: { code: "moscow", city: "москва", country: "россия", countryId: "643", lat: 55.7558, lon: 37.6176 },
    spb: { code: "spb", city: "санкт-петербург", country: "россия", countryId: "643", lat: 59.9343, lon: 30.3351 }
  };
  // Geographic identifiers from ISO 3166-1, independent of the subscription.
  const COUNTRY_CODES = {
    "004":"af", "008":"al", "010":"aq", "012":"dz", "016":"as", "020":"ad", "024":"ao", "028":"ag", "031":"az", "032":"ar",
    "036":"au", "040":"at", "044":"bs", "048":"bh", "050":"bd", "051":"am", "052":"bb", "056":"be", "060":"bm", "064":"bt",
    "068":"bo", "070":"ba", "072":"bw", "074":"bv", "076":"br", "084":"bz", "086":"io", "090":"sb", "092":"vg", "096":"bn",
    "100":"bg", "104":"mm", "108":"bi", "112":"by", "116":"kh", "120":"cm", "124":"ca", "132":"cv", "136":"ky", "140":"cf",
    "144":"lk", "148":"td", "152":"cl", "156":"cn", "158":"tw", "162":"cx", "166":"cc", "170":"co", "174":"km", "175":"yt",
    "178":"cg", "180":"cd", "184":"ck", "188":"cr", "191":"hr", "192":"cu", "196":"cy", "203":"cz", "204":"bj", "208":"dk",
    "212":"dm", "214":"do", "218":"ec", "222":"sv", "226":"gq", "231":"et", "232":"er", "233":"ee", "234":"fo", "238":"fk",
    "239":"gs", "242":"fj", "246":"fi", "248":"ax", "250":"fr", "254":"gf", "258":"pf", "260":"tf", "262":"dj", "266":"ga",
    "268":"ge", "270":"gm", "275":"ps", "276":"de", "288":"gh", "292":"gi", "296":"ki", "300":"gr", "304":"gl", "308":"gd",
    "312":"gp", "316":"gu", "320":"gt", "324":"gn", "328":"gy", "332":"ht", "334":"hm", "336":"va", "340":"hn", "344":"hk",
    "348":"hu", "352":"is", "356":"in", "360":"id", "364":"ir", "368":"iq", "372":"ie", "376":"il", "380":"it", "384":"ci",
    "388":"jm", "392":"jp", "398":"kz", "400":"jo", "404":"ke", "408":"kp", "410":"kr", "414":"kw", "417":"kg", "418":"la",
    "422":"lb", "426":"ls", "428":"lv", "430":"lr", "434":"ly", "438":"li", "440":"lt", "442":"lu", "446":"mo", "450":"mg",
    "454":"mw", "458":"my", "462":"mv", "466":"ml", "470":"mt", "474":"mq", "478":"mr", "480":"mu", "484":"mx", "492":"mc",
    "496":"mn", "498":"md", "499":"me", "500":"ms", "504":"ma", "508":"mz", "512":"om", "516":"na", "520":"nr", "524":"np",
    "528":"nl", "531":"cw", "533":"aw", "534":"sx", "535":"bq", "540":"nc", "548":"vu", "554":"nz", "558":"ni", "562":"ne",
    "566":"ng", "570":"nu", "574":"nf", "578":"no", "580":"mp", "581":"um", "583":"fm", "584":"mh", "585":"pw", "586":"pk",
    "591":"pa", "598":"pg", "600":"py", "604":"pe", "608":"ph", "612":"pn", "616":"pl", "620":"pt", "624":"gw", "626":"tl",
    "630":"pr", "634":"qa", "638":"re", "642":"ro", "643":"ru", "646":"rw", "652":"bl", "654":"sh", "659":"kn", "660":"ai",
    "662":"lc", "663":"mf", "666":"pm", "670":"vc", "674":"sm", "678":"st", "682":"sa", "686":"sn", "688":"rs", "690":"sc",
    "694":"sl", "702":"sg", "703":"sk", "704":"vn", "705":"si", "706":"so", "710":"za", "716":"zw", "724":"es", "728":"ss",
    "729":"sd", "732":"eh", "740":"sr", "744":"sj", "748":"sz", "752":"se", "756":"ch", "760":"sy", "762":"tj", "764":"th",
    "768":"tg", "772":"tk", "776":"to", "780":"tt", "784":"ae", "788":"tn", "792":"tr", "795":"tm", "796":"tc", "798":"tv",
    "800":"ug", "804":"ua", "807":"mk", "818":"eg", "826":"gb", "831":"gg", "832":"je", "833":"im", "834":"tz", "840":"us",
    "850":"vi", "854":"bf", "858":"uy", "860":"uz", "862":"ve", "876":"wf", "882":"ws", "887":"ye", "894":"zm",
  };
  const ROUTES = {
    auto: {
      title: "автоподбор",
      eyebrow: "два доступных выхода",
      nodes: [],
      links: [],
      steps: [["вы", "устройство"], ["auto", "проверка точек"], ["web", "интернет"]],
      description: ""
    },
    "ru-de": {
      title: "россия + германия",
      eyebrow: "двойной маршрут",
      nodes: ["moscow", "de"], links: [["moscow", "de"]],
      steps: [["вы", "устройство"], ["ru", "вход · москва"], ["de", "выход · франкфурт"], ["web", "интернет"]],
      description: "трафик сначала входит в точку в москве, затем идёт внутри сети во франкфурт и выходит в интернет из германии."
    }
  };
  const EN_COPY = {
    "\u0441\u0448\u0430": "USA",
    "польша": "Poland",
    "канада": "Canada",
    "москва": "Moscow",
    "амстердам": "Amsterdam",
    "нидерланды": "Netherlands",
    "франкфурт": "Frankfurt",
    "франкфурт-на-майне": "Frankfurt am Main",
    "германия": "Germany",
    "хельсинки": "Helsinki",
    "милан": "Milan",
    "финляндия": "Finland",
    "италия": "Italy",
    "выход": "Exit",
    "санкт-петербург": "Saint Petersburg",
    "россия": "Russia",
    "ваша сеть": "Your network",
    "вход в сеть": "Network entry",
    "примерно по ip": "Approximate by IP",
    "вы": "You",
    "устройство": "Device",
    "интернет": "Internet",
    "доступные выходы": "Available exits",
    "проверка точек": "Checking nodes",
    "вход · петербург": "Entry · Saint Petersburg",
    "выход · франкфурт": "Exit · Frankfurt"
  };
  const EN_ROUTES = {
    auto: {
      title: "Auto-select",
      eyebrow: "available exits",
      steps: [["you", "device"], ["auto", "checking nodes"], ["web", "internet"]],
      description: "The shared entry chooses an available exit in Amsterdam, Frankfurt, Helsinki, Saint Petersburg, or Milan based on network conditions."
    },
    "ru-de": {
      title: "Russia + Germany",
      eyebrow: "double route",
      steps: [["you", "device"], ["ru", "entry · Moscow"], ["de", "exit · Frankfurt"], ["web", "internet"]],
      description: "Traffic first enters through Moscow, then travels inside the network to Frankfurt and exits in Germany."
    }
  };

  function clamp(value, min, max) { return Math.max(min, Math.min(max, value)); }
  function mix(a, b, amount) { return a + (b - a) * amount; }
  function segmentsIntersect(ax, ay, bx, by, cx, cy, dx, dy) {
    const abx = bx - ax, aby = by - ay, cdx = dx - cx, cdy = dy - cy;
    const denom = abx * cdy - aby * cdx;
    if (Math.abs(denom) < 1e-6) return false;
    const acx = cx - ax, acy = cy - ay;
    const t = (acx * cdy - acy * cdx) / denom;
    const u = (acx * aby - acy * abx) / denom;
    return t > 0.02 && t < 0.98 && u > 0.02 && u < 0.98;
  }
  function segmentIntersectsRect(ax, ay, bx, by, left, top, right, bottom) {
    if (Math.max(ax, bx) < left || Math.min(ax, bx) > right || Math.max(ay, by) < top || Math.min(ay, by) > bottom) return false;
    if (ax >= left && ax <= right && ay >= top && ay <= bottom) return true;
    if (bx >= left && bx <= right && by >= top && by <= bottom) return true;
    return segmentsIntersect(ax, ay, bx, by, left, top, right, top) ||
      segmentsIntersect(ax, ay, bx, by, right, top, right, bottom) ||
      segmentsIntersect(ax, ay, bx, by, right, bottom, left, bottom) ||
      segmentsIntersect(ax, ay, bx, by, left, bottom, left, top);
  }
  function dot(a, b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
  function vector(lat, lon) {
    const phi = lat * DEG;
    const lambda = lon * DEG;
    return { x: Math.cos(phi) * Math.cos(lambda), y: Math.sin(phi), z: Math.cos(phi) * Math.sin(lambda) };
  }
  function slerp(a, b, amount) {
    const omega = Math.acos(clamp(dot(a, b), -1, 1));
    if (omega < 0.0001) return a;
    const sine = Math.sin(omega);
    const first = Math.sin((1 - amount) * omega) / sine;
    const second = Math.sin(amount * omega) / sine;
    return { x: a.x * first + b.x * second, y: a.y * first + b.y * second, z: a.z * first + b.z * second };
  }
  function normalize(point) {
    const length = Math.hypot(point.x, point.y, point.z) || 1;
    return { x: point.x / length, y: point.y / length, z: point.z / length };
  }
  function cross(a, b) {
    return {
      x: a.y * b.z - a.z * b.y,
      y: a.z * b.x - a.x * b.z,
      z: a.x * b.y - a.y * b.x
    };
  }
  function locationFromVector(point) {
    return { lat: Math.asin(clamp(point.y, -1, 1)) / DEG, lon: Math.atan2(point.z, point.x) / DEG };
  }
  function nearestLongitude(from, target) {
    return from + ((((target - from) + 540) % 360) - 180);
  }

  function decodeTopology(topology) {
    const scale = topology.transform.scale;
    const translate = topology.transform.translate;
    const decoded = topology.arcs.map(function (arc) {
      let x = 0;
      let y = 0;
      return arc.map(function (delta) {
        x += delta[0];
        y += delta[1];
        return [x * scale[0] + translate[0], y * scale[1] + translate[1]];
      });
    });

    function resolve(index) {
      const points = decoded[index < 0 ? ~index : index];
      return index < 0 ? points.slice().reverse() : points;
    }
    function ring(arcIndexes) {
      const result = [];
      arcIndexes.forEach(function (index, arcIndex) {
        const points = resolve(index);
        points.forEach(function (point, pointIndex) {
          if (arcIndex && pointIndex === 0) return;
          result.push(point);
        });
      });
      return result;
    }

    function unwrapRing(ring) {
      if (!ring.length) return ring;
      let previous = ring[0][0];
      return ring.map(function (point, index) {
        if (!index) return [point[0], point[1]];
        let longitude = point[0];
        while (longitude - previous > 180) longitude -= 360;
        while (longitude - previous < -180) longitude += 360;
        previous = longitude;
        return [longitude, point[1]];
      });
    }
    function polygonRecord(rings) {
      const geographicRings = rings.map(unwrapRing);
      return {
        rings: geographicRings,
        vectors: geographicRings.map(function (points) {
          return points.map(function (point) { return vector(point[1], point[0]); });
        })
      };
    }
    function geometryPolygons(geometry) {
      const groups = geometry.type === "Polygon" ? [geometry.arcs] : geometry.arcs;
      return groups.map(function (polygon) { return polygonRecord(polygon.map(ring)); });
    }
    function boundaryLine(points) {
      return points.map(function (point) {
        return { lat: point[1], lon: point[0], vector: vector(point[1], point[0]) };
      });
    }

    const countries = topology.objects.countries.geometries.map(function (geometry) {
      return {
        id: String(geometry.id).padStart(3, "0"),
        name: geometry.properties && geometry.properties.name,
        polygons: geometryPolygons(geometry)
      };
    });
    for (const country of countries) {
      const code = COUNTRY_CODES[country.id];
      if (!code || LOCATIONS[code] || !country.polygons.length) continue;
      const ring = country.polygons.reduce((largest, polygon) =>
        polygon.rings[0].length > largest.length ? polygon.rings[0] : largest, []);
      if (!ring.length) continue;
      const center = locationFromVector(normalize(ring.reduce((total, point) => {
        const v = vector(point[1], point[0]);
        return { x: total.x + v.x, y: total.y + v.y, z: total.z + v.z };
      }, { x: 0, y: 0, z: 0 })));
      const name = code === "us" ? "\u0441\u0448\u0430"
        : code === "pl" ? "польша"
        : code === "ca" ? "канада"
        : country.name || code.toUpperCase();
      const coords = code === "ca" ? { lat: 56.1304, lon: -106.3468 } : center;
      LOCATIONS[code] = { code, city: name, country: name, countryId: country.id, ...coords };
      LOCATION_ORDER.push(code);
      ROUTES[code] = { title: LOCATIONS[code].city, eyebrow: "", nodes: [code], links: [], steps: [], description: "" };
    }
    const targetBoundaryLines = countries.flatMap(function (country) {
      return country.polygons.flatMap(function (polygon) {
        return polygon.rings.map(function (points) {
          return { countryId: country.id, points: boundaryLine(points) };
        });
      });
    });
    // The land object shares arc indices with the country polygons.
    const coast = new Set((topology.objects.land?.geometries || []).flatMap(g => g.arcs.flat(2))
      .map(index => index < 0 ? ~index : index));
    const boundaryLines = decoded.map(boundaryLine);
    return {
      boundaryLines,
      countryBorders: boundaryLines.filter((_, index) => !coast.has(index)),
      targetBoundaryLines: targetBoundaryLines,
      landPolygons: countries.flatMap(function (country) {
        return country.polygons.map(function (polygon) { return { rings: polygon.vectors }; });
      })
    };
  }

  class NetworkAtlas {
    constructor(root, options) {
      this.root = root;
      this.canvas = root.querySelector("canvas");
      this.context = this.canvas.getContext("2d");
      this.tooltip = root.querySelector("[data-atlas-tooltip]");
      this.options = options || {};
      this.wheelZoomOnly = Boolean(this.options.wheelZoomOnly);
      this.variant = this.options.variant || "home";
      this.idleMotionTimer = 0;
      this.idleFrameTimer = 0;
      this.idleMotionStart = 0;
      this.idleMotionOffset = 0;
      this.idleMotionLatOffset = 0;
      this.selectOnTap = this.options.selectOnTap !== false;
      this.root.dataset.atlasVariant = this.variant;
      this.route = "auto";
      this.language = "ru";
      this.userLocation = null;
      this.autoExitCountry = null;
      this.autoExitRouteKey = null;
      this.labelPlacements = new Map();
      this.routeInitialized = false;
      this.topologyLoaded = false;
      this.requestedAvailableLocationKeys = null;
      this.requestedRoute = null;
      this.requestedAutoExitCountry = null;
      this.requestedAutoRouteKey = null;
      this.lastFocusSignature = null;
      this.routeHops = [];
      this.availableLocationKeys = new Set(LOCATION_ORDER.filter(key => key !== "moscow" && key !== "spb"));
      this.showcaseFocused = false;
      this.overviewMode = false;
      this.connected = false;
      this.hovered = null;
      this.annotationFilter = null;
      this.dragging = false;
      this.activePointers = new Map();
      this.gesturePointers = new Set();
      this.gestureStartedInsideGlobe = false;
      this.pinchDistance = 0;
      this.centerLon = Number.isFinite(this.options.initialLon) ? this.options.initialLon : 15;
      this.centerLat = Number.isFinite(this.options.initialLat) ? this.options.initialLat : 50;
      this.targetLon = this.centerLon;
      this.targetLat = this.centerLat;
      this.zoom = this.options.initialZoom || 1.1;
      this.targetZoom = this.zoom;
      this.lastPointer = { x: 0, y: 0 };
      this.dragSamples = [];
      this.velocityLon = 0;
      this.velocityLat = 0;
      this.width = 0;
      this.height = 0;
      this.centerX = 0;
      this.centerY = 0;
      this.viewportAnchor = null;
      this.radius = 0;
      this.lastFrame = 0;
      this.frame = 0;
      this.visible = true;
      this.reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
      this.boundaryLines = [];
      this.targetBoundaryLines = [];
      this.landPolygons = [];
      this.pixelRatio = 1;
      this.staticCanvas = document.createElement("canvas");
      this.staticContext = this.staticCanvas.getContext("2d");
      this.routeOverlayCanvas = document.createElement("canvas");
      this.routeOverlayContext = this.routeOverlayCanvas.getContext("2d");
      this.foregroundOverlayCanvas = document.createElement("canvas");
      this.foregroundOverlayContext = this.foregroundOverlayCanvas.getContext("2d");
      this.overlayCacheSignature = "";
      this.overlayCacheBuildCount = 0;
      this.cachedRouteLinks = [];
      this.staticDirty = true;
      this.renderCount = 0;
      this.staticRenderCount = 0;
      this.cameraMoving = false;
      this.trafficActive = false;
      this.trafficStartedAt = 0;
      this.selectedTrafficFlow = null;
      this.routeHitSegments = [];
      this.pointerDown = null;
      this.suppressNextClick = false;
      this.projectedNodes = {};
      this.routeSegments = [];
      this.bind();
    }

    async init() {
      let response;
      let lastError;
      for (let attempt = 0; attempt < 3; attempt += 1) {
        try {
          response = await fetch(this.options.topologyUrl, { cache: "force-cache", credentials: "omit" });
          if (!response.ok) throw new Error("geography unavailable: " + response.status);
          break;
        } catch (error) {
          lastError = error;
          if (attempt < 2) await new Promise((resolve) => setTimeout(resolve, 180 * (attempt + 1)));
        }
      }
      if (!response || !response.ok) throw lastError || new Error("geography unavailable");
      const topology = await response.json();
      const geography = decodeTopology(topology);
      this.boundaryLines = geography.boundaryLines;
      this.countryBorders = geography.countryBorders;
      this.targetBoundaryLines = geography.targetBoundaryLines;
      this.landPolygons = geography.landPolygons;
      this.topologyLoaded = true;
      this.root.dataset.atlasStatus = "ready";
      this.root.classList.add("is-ready");
      this.resize();
      if (this.requestedAvailableLocationKeys) {
        this.setAvailableLocations(this.requestedAvailableLocationKeys);
      }
      this.setRoute(this.requestedRoute || this.options.route || "auto", false);
      if (this.requestedAutoExitCountry !== null) this.setAutoExitCountry(this.requestedAutoExitCountry);
      if (this.requestedAutoRouteKey !== null) this.setActiveAutoRoute(this.requestedAutoRouteKey);
      this.render(performance.now());
      this.resetIdleMotion();
      this.root.dispatchEvent(new CustomEvent("deytt:atlas-ready", { detail: { atlas: this } }));
      return this;
    }

    bind() {
      this.canvas.addEventListener("pointerdown", (event) => {
        this.resetIdleMotion();
        if (this.gesturePointers.size === 0) {
          this.gestureStartedInsideGlobe = this.isInsideVisibleGlobe(event.clientX, event.clientY);
        }
        this.gesturePointers.add(event.pointerId);
        if (!this.gestureStartedInsideGlobe) return;
        this.pointerDown = { x: event.clientX, y: event.clientY };
        this.suppressNextClick = false;
        this.activePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
        this.dragging = true;
        this.dragSamples = [];
        this.velocityLon = 0;
        this.velocityLat = 0;
        this.lastPointer = { x: event.clientX, y: event.clientY };
        this.canvas.setPointerCapture(event.pointerId);
        this.root.classList.add("is-dragging");
        if (this.activePointers.size === 2) {
          const points = Array.from(this.activePointers.values());
          this.pinchDistance = Math.hypot(points[1].x - points[0].x, points[1].y - points[0].y);
        }
      });
      this.canvas.addEventListener("pointermove", (event) => {
        if (this.gesturePointers.has(event.pointerId) && !this.gestureStartedInsideGlobe) return;
        const box = this.canvas.getBoundingClientRect();
        const pointer = { x: event.clientX - box.left, y: event.clientY - box.top };
        if (this.activePointers.has(event.pointerId)) this.activePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
        if (this.activePointers.size >= 2) {
          const points = Array.from(this.activePointers.values()).slice(0, 2);
          const distance = Math.hypot(points[1].x - points[0].x, points[1].y - points[0].y);
          if (!this.wheelZoomOnly && this.pinchDistance > 0 && distance > 0) {
            this.targetZoom = this.clampZoom(this.targetZoom * distance / this.pinchDistance);
            this.staticDirty = true;
          }
          this.pinchDistance = distance;
          this.start();
          return;
        }
        if (this.dragging) {
          if (this.pointerDown && Math.hypot(event.clientX - this.pointerDown.x, event.clientY - this.pointerDown.y) > 6)
            this.suppressNextClick = true;
          const dx = event.clientX - this.lastPointer.x;
          const dy = event.clientY - this.lastPointer.y;
          // Use the intended zoom level so drag speed stays consistent while a
          // wheel animation is still settling.
          const now = performance.now();
          const dragScale = 1 / Math.max(1, this.targetZoom);
          const dLon = -dx * 0.28 * dragScale;
          const dLat = dy * 0.2 * dragScale;
          this.centerLon += dLon;
          this.targetLon = this.centerLon;
          this.centerLat = clamp(this.centerLat + dLat, -62, 72);
          this.targetLat = this.centerLat;
          this.staticDirty = true;
          this.dragSamples.push({ t: now, dLon, dLat });
          const cutoff = now - 85;
          while (this.dragSamples.length && this.dragSamples[0].t < cutoff) this.dragSamples.shift();
          this.lastPointer = { x: event.clientX, y: event.clientY };
        } else if (event.pointerType !== "touch") {
          this.updateHover(pointer);
        }
        this.start();
      });
      this.canvas.addEventListener("wheel", (event) => {
        if (!this.isInsideVisibleGlobe(event.clientX, event.clientY)) return;
        this.resetIdleMotion();
        event.preventDefault();
        const delta = event.deltaMode === 1 ? event.deltaY * 18 : event.deltaY;
        // Normalize large mouse-wheel bursts so the camera never jumps between frames.
        const normalizedDelta = clamp(delta, -160, 160);
        this.targetZoom = this.clampZoom(this.targetZoom * Math.exp(-normalizedDelta * .00135));
        this.staticDirty = true;
        this.start();
      }, { passive: false });
      const release = (event) => {
        if (!this.gesturePointers.has(event.pointerId)) return;
        this.gesturePointers.delete(event.pointerId);
        if (event.type === "pointercancel") this.suppressNextClick = false;
        if (!this.gestureStartedInsideGlobe) {
          if (this.gesturePointers.size === 0) this.gestureStartedInsideGlobe = false;
          return;
        }
        this.activePointers.delete(event.pointerId);
        this.pinchDistance = 0;
        this.dragging = this.activePointers.size > 0;
        const remaining = this.activePointers.values().next().value;
        if (remaining) this.lastPointer = remaining;
        else {
          this.root.classList.remove("is-dragging");
          const now = performance.now();
          const cutoff = now - 85;
          while (this.dragSamples.length && this.dragSamples[0].t < cutoff) this.dragSamples.shift();
          const first = this.dragSamples[0];
          const last = this.dragSamples[this.dragSamples.length - 1];
          if (!window.DeyttAtlasBridge && this.dragSamples.length >= 2 && (now - last.t) <= 60) {
            const spanSec = (last.t - first.t) / 1000;
            if (spanSec >= 0.012) {
              const sumLon = this.dragSamples.reduce((s, p) => s + p.dLon, 0);
              const sumLat = this.dragSamples.reduce((s, p) => s + p.dLat, 0);
              this.velocityLon = clamp(sumLon / spanSec, -95, 95);
              this.velocityLat = clamp(sumLat / spanSec, -45, 45);
            } else {
              this.velocityLon = 0;
              this.velocityLat = 0;
            }
          } else {
            this.velocityLon = 0;
            this.velocityLat = 0;
          }
          this.dragSamples = [];
          if (Math.hypot(this.velocityLon, this.velocityLat) < 0.25) {
            this.velocityLon = 0;
            this.velocityLat = 0;
            this.resetIdleMotion();
          }
        }
        if (event.pointerType === "touch") this.setHovered(null);
        if (this.gesturePointers.size === 0) this.gestureStartedInsideGlobe = false;
        this.start();
      };
      // An outside-start mouse drag is intentionally not captured, so finish
      // its bookkeeping at document level if the pointer is released off-canvas.
      document.addEventListener("pointerup", release);
      document.addEventListener("pointercancel", release);
      this.canvas.addEventListener("pointerleave", () => {
        if (!this.dragging) this.setHovered(null);
      });
      this.canvas.addEventListener("click", (event) => {
        if (this.suppressNextClick) { this.suppressNextClick = false; return; }
        const box = this.canvas.getBoundingClientRect();
        const pointer = { x: event.clientX - box.left, y: event.clientY - box.top };
        this.updateHover(pointer);
        const flow = this.findTrafficLineAt(pointer, 14);
        const node = this.projectedNodes[this.hovered];
        // Short links can lie entirely inside the nodes' generous touch padding.
        if (flow && (!node || Math.hypot(pointer.x - node.x, pointer.y - node.y) > NODE_TAP_CORE_RADIUS)) {
          try { window.DeyttAtlasBridge?.onTrafficTap?.(flow); } catch (_) { /* Native view may be closing. */ }
          return;
        }
        if (this.hovered && typeof window.deyttMapNodeTapped === "function") {
          window.deyttMapNodeTapped(this.hovered);
          return;
        }
        if (!this.selectOnTap || !this.hovered || this.hovered === "user") return;
        this.setRoute(this.hovered === "ru" && this.route === "de" ? "ru-de" : this.hovered);
      });
      this.canvas.addEventListener("keydown", (event) => {
        if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "+", "=", "-", "_", "0"].includes(event.key)) return;
        if (this.wheelZoomOnly && ["+", "=", "-", "_", "0"].includes(event.key)) {
          event.preventDefault();
          return;
        }
        event.preventDefault();
        if (event.key === "ArrowLeft") this.targetLon -= 9;
        if (event.key === "ArrowRight") this.targetLon += 9;
        if (event.key === "ArrowUp") this.targetLat = clamp(this.targetLat + 7, -62, 72);
        if (event.key === "ArrowDown") this.targetLat = clamp(this.targetLat - 7, -62, 72);
        if (event.key === "+" || event.key === "=") this.targetZoom = this.clampZoom(this.targetZoom * 1.2);
        if (event.key === "-" || event.key === "_") this.targetZoom = this.clampZoom(this.targetZoom / 1.2);
        if (event.key === "0") this.targetZoom = this.clampZoom(1);
        this.staticDirty = true;
        this.start();
      });
      new ResizeObserver(() => this.resize()).observe(this.canvas);
      new IntersectionObserver((entries) => {
        this.visible = entries[0].isIntersecting;
        this.resetIdleMotion();
        if (this.visible) this.start();
      }, { rootMargin: "180px 0px" }).observe(this.canvas);
      new MutationObserver(() => {
        if (window.DeyttAtlasBridge && this.nativeMap !== (document.documentElement.dataset.atlasMaterialPalette === "true")) {
          this.resize();
          return;
        }
        this.staticDirty = true;
        this.start();
      }).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme", "data-atlas-material-palette"] });
      this.reducedMotion.addEventListener("change", () => {
        this.staticDirty = true;
        this.resetIdleMotion();
        this.start();
      });
      document.addEventListener("visibilitychange", () => {
        this.resetIdleMotion();
        if (document.hidden && this.frame) {
          cancelAnimationFrame(this.frame);
          this.frame = 0;
        } else if (!document.hidden) {
          this.lastFrame = 0;
          this.start();
        }
      });
    }

    resize() {
      const rectangle = this.canvas.getBoundingClientRect();
      const previousWidth = this.width;
      const previousHeight = this.height;
      const pixelRatioCap = this.options.pixelRatioCap ||
        (navigator.connection && navigator.connection.saveData
          ? SAVE_DATA_PIXEL_RATIO_CAP
          : rectangle.width < 520 ? MOBILE_PIXEL_RATIO_CAP : DESKTOP_PIXEL_RATIO_CAP);
      const pixelRatioFloor = Math.min(this.options.pixelRatioFloor || 1, pixelRatioCap);
      const nativeMap = window.DeyttAtlasBridge && document.documentElement.dataset.atlasMaterialPalette === "true";
      this.nativeMap = nativeMap;
      this.fastGeography = false;
      const ratio = nativeMap ? window.devicePixelRatio || 1
        : Math.min(Math.max(window.devicePixelRatio || 1, pixelRatioFloor), pixelRatioCap);
      this.pixelRatio = ratio;
      this.width = Math.max(1, nativeMap ? rectangle.width : Math.round(rectangle.width));
      this.height = Math.max(1, nativeMap ? rectangle.height : Math.round(rectangle.height));
      if ((!window.DeyttAtlasBridge && (this.width !== previousWidth || this.height !== previousHeight)) ||
          (this.width < 520) !== (previousWidth < 520)) this.labelPlacements.clear();
      this.canvas.width = Math.round(this.width * ratio);
      this.canvas.height = Math.round(this.height * ratio);
      const sx = nativeMap ? this.canvas.width / this.width : ratio;
      const sy = nativeMap ? this.canvas.height / this.height : ratio;
      this.context.setTransform(sx, 0, 0, sy, 0, 0);
      // Material composites the globe, routes and labels at the same physical resolution.
      const geographyRatio = window.DeyttAtlasBridge && !nativeMap ? Math.min(ratio, ANDROID_GEOGRAPHY_PIXEL_RATIO_CAP) : ratio;
      this.staticCanvas.width = Math.round(this.width * geographyRatio);
      this.staticCanvas.height = Math.round(this.height * geographyRatio);
      this.staticContext.setTransform(nativeMap ? sx : geographyRatio, 0, 0, nativeMap ? sy : geographyRatio, 0, 0);
      [this.routeOverlayCanvas, this.foregroundOverlayCanvas].forEach((canvas) => {
        canvas.width = this.canvas.width;
        canvas.height = this.canvas.height;
      });
      this.routeOverlayContext.setTransform(sx, 0, 0, sy, 0, 0);
      this.foregroundOverlayContext.setTransform(sx, 0, 0, sy, 0, 0);
      const anchor = this.viewportAnchor;
      this.centerX = anchor ? anchor.x + anchor.width / 2 : this.width / 2;
      this.centerY = anchor ? anchor.y + anchor.height / 2 : this.height / 2;
      this.radius = Math.min(anchor ? anchor.width : this.width, anchor ? anchor.height : this.height) * (this.width < 520 ? 0.405 : 0.43);
      this.staticDirty = true;
      this.start();
    }

    setViewportAnchor(x, y, width, height) {
      if (![x, y, width, height].every(Number.isFinite) || width <= 0 || height <= 0) return;
      this.viewportAnchor = { x, y, width, height };
      this.resize();
    }

    isInsideVisibleGlobe(clientX, clientY) {
      const box = this.canvas.getBoundingClientRect();
      if (window.DeyttAtlasBridge) {
        return Math.hypot(clientX - box.left - this.centerX, clientY - box.top - this.centerY) <= this.radius * this.zoom;
      }
      const radius = Math.max(0, this.radius * this.zoom - .5);
      return Math.hypot(clientX - box.left - box.width / 2, clientY - box.top - box.height / 2) <= radius;
    }

    basis() {
      const phi = (this.centerLat + (this.idleMotionLatOffset || 0)) * DEG;
      const lambda = (this.centerLon + this.idleMotionOffset) * DEG;
      return {
        east: { x: -Math.sin(lambda), y: 0, z: Math.cos(lambda) },
        north: { x: -Math.sin(phi) * Math.cos(lambda), y: Math.cos(phi), z: -Math.sin(phi) * Math.sin(lambda) },
        forward: { x: Math.cos(phi) * Math.cos(lambda), y: Math.sin(phi), z: Math.cos(phi) * Math.sin(lambda) }
      };
    }

    projectVector(point, lift) {
      const basis = this.currentBasis;
      const l = lift || 1;
      const scale = this.radius * this.zoom * l;
      return {
        x: this.centerX + dot(point, basis.east) * scale,
        y: this.centerY - dot(point, basis.north) * scale,
        z: dot(point, basis.forward),
        lift: l
      };
    }

    projectLocation(location, lift) { return this.projectVector(vector(location.lat, location.lon), lift); }

    clampZoom(value) { return clamp(value, .82, MAX_ZOOM); }

    colors() {
      if (document.documentElement.dataset.atlasPalette === "android") {
        if (document.documentElement.dataset.atlasMaterialPalette === "true") {
          const darkMaterial = document.documentElement.dataset.theme === "dark";
          const node = darkMaterial ? "#E4D5FF" : "#624695";
          const upload = darkMaterial ? "#F1EBFF" : "#51426F";
          const ocean = darkMaterial ? "#49415C" : "#D1AFE9";
          const halo = darkMaterial ? "#B5A2E8" : "#9B82D0";
          return {
            matte: true, routeFocus: true, grid: null,
            sphereLight: darkMaterial ? "#655B79" : "#E8D4F8",
            sphereMid: ocean, sphereShade: darkMaterial ? "#2D273A" : "#C39FDD",
            rimLight: darkMaterial ? "#CFC2EF" : "#FFF3FF", sphereEdge: "transparent",
            atmosphere: "transparent", atmosphereSoft: "transparent",
            landHighlight: darkMaterial ? "#A298BD" : "#F1DFFF",
            land: darkMaterial ? "#817196" : "#D7B9EF",
            landLow: darkMaterial ? "#594C6C" : "#BF96DD",
            landShadow: darkMaterial ? "#110A2097" : "#67398680",
            landWall: darkMaterial ? "#463B54" : "#AA82C9",
            landLip: darkMaterial ? "#C6BADC" : "#FFF1FF",
            limb: darkMaterial ? "#181425" : "#A164C7",
            landDim: darkMaterial ? "#69597D" : "#CDAAE8",
            border: darkMaterial ? "#423752" : "#AB85C8", borderAlpha: .32, borderWidth: .85,
            borderHot: node, borderGlow: "transparent", route: upload, routeHot: node,
            upload, download: darkMaterial ? "#B5C4FF" : "#4358AC", control: darkMaterial ? "#D5A9F5" : "#873BAA",
            particle: "#FFFFFF", trafficGlow: darkMaterial,
            node, nodeCore: node, lineEdgeAlpha: darkMaterial ? 0 : .3,
            label: darkMaterial ? "#F4EEFC" : "#292139", labelMuted: darkMaterial ? "#CFC5DE" : "#5F5570",
            labelBg: darkMaterial ? "#272330" : "#FFFFFF", labelLeader: node, labelBorder: node,
            nodeHalo: halo, nodeHoverHalo: halo, nodeUserHalo: halo
          };
        }
        return {
          matte: true,
          sphereLight: "#232323", sphereMid: "#101010", sphereShade: "#000000",
          sphereEdge: "rgba(120,145,175,.34)", atmosphere: "transparent", atmosphereSoft: "transparent", rimLight: "rgba(180,205,235,.28)",
          grid: null, land: "#5C5C5C", landDim: "#323232", landHot: "#848484",
          landHighlight: "#707070", landRelief: "#101010", landLow: "#0D0D0D",
          border: "#ABABAB", borderAlpha: .28, borderWidth: .7, borderHot: "#A8D0C0",
          borderGlow: "transparent", route: "#A89570", routeHot: "#DEBD83",
          download: "#DEBD83", downloadHot: "#F1DAB1", upload: "#91D4BC", uploadHot: "#C2E9DB",
          control: "#AEB1CD", controlHot: "#D9DAE9",
          node: "#F5F5F5", nodeCore: "#91D4BC", label: "#F5F5F5", labelMuted: "#A9A9A9",
          labelBg: "rgba(13,13,13,.86)", labelLeader: "#A0A0A0", labelBorder: "#525252"
        };
      }
      const windowsPalette = document.documentElement.dataset.atlasPalette === "windows";
      const windowsDark = document.documentElement.dataset.theme !== "light";
      if (windowsPalette) return windowsDark ? {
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
        download: "#D99000", downloadHot: "#FFC857", upload: "#10A889", uploadHot: "#79D6C1",
        control: "#6E5BB4", controlHot: "#A58CEB",
        node: "#FFFFFF", nodeCore: "#123A67", label: "#1B2938", labelMuted: "#4D6175", labelBg: "rgba(246,247,251,.96)", labelLeader: "#354B60", labelBorder: "rgba(53,75,96,.22)"
      };
      const observatory = this.variant === "observatory";
      if (observatory) return {
        sphereLight: "#101832", sphereMid: "#0a1122", sphereShade: "#060a15", sphereEdge: "rgba(129,226,255,.42)", atmosphere: "rgba(99,126,255,.20)", atmosphereSoft: "rgba(99,126,255,.1)", rimLight: "rgba(129,226,255,.4)",
        grid: null, land: "rgba(196,212,248,.28)", landDim: "rgba(150,166,212,.30)", landHot: "#7fe0ff",
        border: "rgba(186,203,248,.20)", borderHot: "#7fe0ff", borderGlow: "rgba(129,226,255,.78)", route: "#5d6eff", routeHot: "#7fe0ff",
        download: "#ff62b0", downloadHot: "#ffd166", upload: "#63dfb3", uploadHot: "#b8f6dc",
        node: "#f6fbff", nodeCore: "#63dfb3", label: "#f7f9ff", labelMuted: "#9daac4", labelBg: "rgba(8,13,27,.91)"
      };
      const dark = document.documentElement.dataset.theme === "dark";
      return dark ? {
        sphereLight: "#101827", sphereMid: "#0b121d", sphereShade: "#070c13", sphereEdge: "rgba(140,163,255,.38)", atmosphere: "rgba(104,130,255,.16)", atmosphereSoft: "rgba(104,130,255,.07)", rimLight: "rgba(160,180,255,.26)",
        grid: "rgba(143,166,220,.08)", land: "rgba(178,199,250,.48)", landDim: "rgba(131,155,212,.25)", landHot: "rgba(122,232,255,1)",
        border: "rgba(168,191,242,.26)", borderHot: "rgba(133,234,255,.88)", borderGlow: "rgba(133,234,255,.58)", route: "#397f94", routeHot: "#8de8e4",
        download: "#f04d9e", downloadHot: "#ffc857", upload: "#73e0b5", uploadHot: "#c2f7df",
        node: "#f7f9ff", nodeCore: "#73e0b5", label: "#f5f7ff", labelMuted: "#9daac4", labelBg: "rgba(8,12,19,.94)"
      } : {
        /* Light theme: a saturated blue marble. The light panel needs contrast,
         * not another pale surface — deep ocean, crisp white coastlines and
         * bright traffic read far better than light-blue lines on near-white. */
        sphereLight: "#5d78ea", sphereMid: "#2c41b4", sphereShade: "#131f5e", sphereEdge: "rgba(168,190,255,.55)", atmosphere: "rgba(90,110,246,.4)", atmosphereSoft: "rgba(99,126,255,.16)", rimLight: "rgba(255,255,255,.85)",
        grid: "rgba(255,255,255,.13)", land: "rgba(255,255,255,.92)", landDim: "rgba(214,227,255,.55)", landHot: "rgba(110,231,255,1)",
        border: "rgba(255,255,255,.92)", borderAlpha: .52, borderHot: "rgba(140,240,255,.95)", borderGlow: "rgba(110,231,255,.72)", route: "#8ea4ff", routeHot: "#67e8f9",
        download: "#ff5fa8", downloadHot: "#ffc857", upload: "#34d399", uploadHot: "#a7f3d0",
        node: "#ffffff", nodeCore: "#34d399", label: "#f5f7ff", labelMuted: "rgba(224,234,255,.82)", labelBg: "rgba(13,20,48,.88)"
      };
    }

    drawSphere(colors) {
      const context = this.context;
      const x = this.centerX;
      const y = this.centerY;
      const radius = this.radius * this.zoom;

      if (colors.routeFocus) {
        const ocean = context.createRadialGradient(x - radius * .21, y - radius * .24, 0, x, y, radius);
        ocean.addColorStop(0, colors.sphereLight);
        ocean.addColorStop(.52, colors.sphereMid);
        ocean.addColorStop(1, colors.sphereShade);
        context.fillStyle = ocean;
        context.beginPath();
        context.arc(x, y, radius, 0, TAU);
        context.fill();
        return;
      }

      /* Outer atmosphere: a wide luminous halo that breathes slightly while
       * the camera moves, drawn behind the sphere so land and routes stay
       * untouched. */
      const haloScale = this.cameraMoving ? 1.5 : 1.34;
      const halo = context.createRadialGradient(x, y, radius * .96, x, y, radius * haloScale);
      halo.addColorStop(0, colors.atmosphere);
      halo.addColorStop(.4, colors.atmosphereSoft);
      halo.addColorStop(1, "rgba(0,0,0,0)");
      context.save();
      context.globalCompositeOperation = "lighter";
      context.fillStyle = halo;
      context.beginPath();
      context.arc(x, y, radius * haloScale, 0, TAU);
      context.fill();
      context.restore();

      const gradient = context.createRadialGradient(x - radius * .36, y - radius * .42, radius * .03, x + radius * .12, y + radius * .16, radius * 1.14);
      gradient.addColorStop(0, colors.sphereLight);
      gradient.addColorStop(colors.matte ? .26 : .55, colors.sphereLight);
      gradient.addColorStop(.86, colors.sphereMid);
      gradient.addColorStop(1, colors.sphereShade);
      context.save();
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.clip();
      context.fillStyle = gradient;
      context.fill();
      if (colors.matte) {
        context.restore();
        context.save();
        context.strokeStyle = document.documentElement.dataset.atlasMaterialPalette === "true"
          ? colors.sphereEdge || "rgba(110, 128, 150, 0.24)"
          : "rgba(110, 128, 150, 0.24)";
        context.lineWidth = 0.9;
        context.beginPath();
        context.arc(x, y, radius, 0, TAU);
        context.stroke();
        context.restore();
        return;
      }
      /* Lit limb: two short bright arcs on the light side only — left-top
       * and right-bottom of the light source — instead of a full outline. */
      context.save();
      context.lineWidth = Math.max(1.5, radius * 0.012);
      context.lineCap = "round";
      context.strokeStyle = colors.rimLight;
      context.shadowColor = colors.rimLight;
      context.shadowBlur = radius * 0.035;
      const rimArc = (startAngle, endAngle, alpha) => {
        context.save();
        context.globalAlpha = alpha;
        context.beginPath();
        context.arc(x, y, radius - context.lineWidth * 0.6 + 0.5, startAngle, endAngle);
        context.stroke();
        context.restore();
      };
      rimArc(Math.PI * 0.98, Math.PI * 1.52, 0.5);
      rimArc(Math.PI * 0.06, Math.PI * 0.4, 0.28);
      context.restore();
      context.restore();

      context.strokeStyle = colors.sphereEdge;
      context.lineWidth = 1;
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.stroke();
      const gloss = context.createRadialGradient(x - radius * .42, y - radius * .48, 0, x - radius * .42, y - radius * .48, radius * .82);
      gloss.addColorStop(0, "rgba(255,255,255,.16)");
      gloss.addColorStop(.44, "rgba(255,255,255,.03)");
      gloss.addColorStop(1, "rgba(255,255,255,0)");
      context.fillStyle = gloss;
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.fill();
    }

    drawLand(colors) {
      const context = this.context;
      if (!this.landPolygons.length) return;
      const horizon = 0.012;
      const basis = this.currentBasis;
      const east = basis.east;
      const north = basis.north;
      const fwd = basis.forward;
      const scale = this.radius * this.zoom * 1.001;
      const cx = this.centerX;
      const cy = this.centerY;
      const globeX = cx, globeY = cy;
      const globeRadius = this.radius * this.zoom;

      const findHorizon = (from, to) => {
        const zFrom = from.x * fwd.x + from.y * fwd.y + from.z * fwd.z;
        const zTo = to.x * fwd.x + to.y * fwd.y + to.z * fwd.z;
        const denom = zTo - zFrom;
        const t = Math.abs(denom) > 1e-6 ? clamp((horizon - zFrom) / denom, 0, 1) : 0.5;
        const px = from.x + t * (to.x - from.x);
        const py = from.y + t * (to.y - from.y);
        const pz = from.z + t * (to.z - from.z);
        const len = Math.hypot(px, py, pz) || 1;
        const nx = px / len, ny = py / len, nz = pz / len;
        return {
          x: cx + (nx * east.x + ny * east.y + nz * east.z) * scale,
          y: cy - (nx * north.x + ny * north.y + nz * north.z) * scale,
          z: horizon
        };
      };

      if (!this.projectedRingScratch) this.projectedRingScratch = [];
      const scratch = this.projectedRingScratch;

      const pathForRing = (ring) => {
        const len = ring.length;
        if (len < 3) return [];
        while (scratch.length < len) scratch.push({ x: 0, y: 0, z: 0 });
        let firstHidden = -1;
        let visibleCount = 0;
        for (let i = 0; i < len; i++) {
          const pt = ring[i];
          const z = pt.x * fwd.x + pt.y * fwd.y + pt.z * fwd.z;
          scratch[i].z = z;
          if (z <= horizon) {
            if (firstHidden < 0) firstHidden = i;
          } else {
            visibleCount++;
            scratch[i].x = cx + (pt.x * east.x + pt.y * east.y + pt.z * east.z) * scale;
            scratch[i].y = cy - (pt.x * north.x + pt.y * north.y + pt.z * north.z) * scale;
          }
        }
        if (visibleCount === 0) return [];
        if (firstHidden < 0) return [scratch.slice(0, len)];
        const segments = [];
        let segment = [];
        for (let step = 0; step < len; step += 1) {
          const index = (firstHidden + step) % len;
          const nextIndex = (index + 1) % len;
          const current = scratch[index];
          const next = scratch[nextIndex];
          const currentVisible = current.z > horizon;
          const nextVisible = next.z > horizon;
          if (currentVisible && nextVisible) {
            if (!segment.length) segment.push(current);
            segment.push(next);
          } else if (currentVisible && !nextVisible) {
            if (!segment.length) segment.push(current);
            segment.push(findHorizon(ring[index], ring[nextIndex]));
            if (segment.length > 2) segments.push(segment);
            segment = [];
          } else if (!currentVisible && nextVisible) {
            segment = [findHorizon(ring[index], ring[nextIndex]), next];
          }
        }
        if (segment.length > 2) segments.push(segment);
        return segments;
      };

      const landPath = new Path2D();
      const traceClippedRing = (segment, globeX, globeY) => {
        const first = segment[0];
        const last = segment[segment.length - 1];
        landPath.moveTo(first.x, first.y);
        for (let index = 1; index < segment.length; index += 1) {
          landPath.lineTo(segment[index].x, segment[index].y);
        }

        if (first.z > horizon + .05 || last.z > horizon + .05) {
          landPath.closePath();
          return;
        }

        // A clipped land boundary ends on the globe horizon. Closing it with
        // one straight chord cuts a visible wedge across the sphere. Follow
        // the shorter horizon arc instead so the clipped polygon stays on the
        // globe's silhouette.
        const globeRadius = this.radius * this.zoom * 1.001;
        const startAngle = Math.atan2(first.y - globeY, first.x - globeX);
        const endAngle = Math.atan2(last.y - globeY, last.x - globeX);
        const arc = Math.atan2(Math.sin(startAngle - endAngle), Math.cos(startAngle - endAngle));
        landPath.arc(globeX, globeY, globeRadius, endAngle, endAngle + arc, arc < 0);
        landPath.closePath();
      };

      const traceLand = () => {
        this.landPolygons.forEach((polygon) => polygon.rings.forEach((ring) => {
          pathForRing(ring).forEach((segment) => traceClippedRing(segment, globeX, globeY));
        }));
      };
      // Zoom and native viewport changes only transform the same projected coastline.
      const effectiveLon = this.centerLon + (this.idleMotionOffset || 0);
      const effectiveLat = this.centerLat + (this.idleMotionLatOffset || 0);
      const cached = this.landPathCache;
      if (cached && cached.lon === effectiveLon && cached.lat === effectiveLat && cached.polygons === this.landPolygons) {
        landPath.addPath(cached.path, new DOMMatrix().translate(cx, cy).scale(scale / cached.scale).translate(-cached.cx, -cached.cy));
      } else {
        traceLand();
        this.landPathCache = { path: landPath, lon: effectiveLon, lat: effectiveLat, polygons: this.landPolygons, scale, cx, cy };
      }
      if (colors.routeFocus) {
        this.drawMaterialLand(landPath, colors, globeRadius);
        return;
      }
      const landLight = context.createLinearGradient(
        globeX - globeRadius * .62, globeY - globeRadius * .68,
        globeX + globeRadius * .58, globeY + globeRadius * .72);
      landLight.addColorStop(0, colors.landHighlight || colors.land);
      landLight.addColorStop(.22, colors.land);
      landLight.addColorStop(.68, colors.landDim);
      landLight.addColorStop(1, colors.landLow || colors.landDim);
      const landEdge = context.createLinearGradient(
        globeX - globeRadius * .72, globeY - globeRadius * .7,
        globeX + globeRadius * .62, globeY + globeRadius * .74);
      landEdge.addColorStop(0, colors.landHighlight || colors.land);
      landEdge.addColorStop(.52, colors.landDim);
      landEdge.addColorStop(1, colors.landRelief || colors.landLow || colors.landDim);
      context.save();
      const isLight = document.documentElement.dataset.theme === "light";
      const relief = this.options.landDepth === false && !isLight ? 0 : (isLight ? 1.5 : clamp(globeRadius * .014, 2, 5));
      if (relief) {
        context.save();
        const shadowOffsetX = isLight ? 0.6 : (relief * .24);
        const shadowOffsetY = isLight ? 1.4 : (relief * .56);
        context.translate(shadowOffsetX, shadowOffsetY);
        context.fillStyle = colors.landRelief || (isLight ? "rgba(18,55,95,.22)" : "rgba(12,22,34,.64)");
        context.globalAlpha = isLight ? .50 : .68;
        context.fill(landPath, "evenodd");
        context.restore();
      }

      context.fillStyle = landLight;
      context.globalAlpha = colors.landAlpha ?? .98;
      context.fill(landPath, "evenodd");
      context.shadowColor = "transparent";
      context.shadowBlur = 0;
      context.shadowOffsetX = 0;
      context.shadowOffsetY = 0;
      context.globalAlpha = isLight ? .45 : (relief ? .48 : .20);
      context.lineWidth = isLight ? 0.8 : clamp(globeRadius * .0032, .8, 1.3);
      context.strokeStyle = landEdge;
      context.stroke(landPath);
      context.restore();
    }

    drawMaterialLand(path, colors, radius) {
      const ctx = this.context;
      const x = this.centerX, y = this.centerY;
      const depth = clamp(radius * .006, .8, 1.8);
      const pixelDepth = depth * ctx.getTransform().a;
      // The side wall and its contact shadow follow the lower-right coast.
      ctx.save();
      ctx.translate(depth * .45, depth);
      ctx.fillStyle = colors.landWall;
      ctx.shadowOffsetX = pixelDepth * .45;
      ctx.shadowOffsetY = pixelDepth * .8;
      ctx.shadowBlur = pixelDepth * 1.8;
      ctx.shadowColor = colors.landShadow;
      ctx.fill(path, "evenodd");
      ctx.restore();

      // A subpixel lip faces the key light. Shared polygon edges cancel in the fill.
      ctx.save();
      ctx.translate(-depth * .24, -depth * .38);
      ctx.fillStyle = colors.landLip;
      ctx.fill(path, "evenodd");
      ctx.restore();
      const face = ctx.createRadialGradient(x - .42 * radius, y - .64 * radius, 0,
        x - .12 * radius, y - .22 * radius, radius * 1.25);
      face.addColorStop(0, colors.landHighlight);
      face.addColorStop(.48, colors.land);
      face.addColorStop(.75, colors.landDim);
      face.addColorStop(1, colors.landLow);
      ctx.fillStyle = face;
      ctx.fill(path, "evenodd");

      if (this.fastGeography) return;
      // Stable, fine-grained surface finish. Tile in physical pixels only on land.
      if (!this.landGrain) {
        const tile = document.createElement("canvas");
        tile.width = tile.height = 128;
        const paint = tile.getContext("2d");
        const pixels = paint.createImageData(tile.width, tile.height);
        let seed = 17;
        for (let i = 0; i < pixels.data.length; i += 4) {
          seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
          pixels.data[i] = pixels.data[i + 1] = pixels.data[i + 2] = seed >>> 24;
          pixels.data[i + 3] = 9;
        }
        paint.putImageData(pixels, 0, 0);
        this.landGrain = ctx.createPattern(tile, "repeat");
      }
      this.landGrain.setTransform(ctx.getTransform().inverse());
      ctx.fillStyle = this.landGrain;
      ctx.fill(path, "evenodd");
    }

    routeBorderGradient(colors) {
      const keys = new Set(this.routeLinks().flat());
      const points = Array.from(keys, key => this.projectLocation(key === "user" ? this.userLocation : LOCATIONS[key], 1))
        .filter(point => point.z > .012);
      if (!points.length) return null;
      const xs = points.map(point => point.x), ys = points.map(point => point.y);
      const x = (Math.min(...xs) + Math.max(...xs)) / 2;
      const y = (Math.min(...ys) + Math.max(...ys)) / 2;
      const radius = this.radius * this.zoom;
      const reach = Math.max(radius * 105 / 184, ...points.map(point => Math.hypot(point.x - x, point.y - y) + radius * .3));
      const gradient = this.context.createRadialGradient(x, y, 0, x, y, reach);
      gradient.addColorStop(0, colors.border);
      gradient.addColorStop(.36, colors.border);
      gradient.addColorStop(1, "transparent");
      return gradient;
    }

    drawBorders(colors) {
      const context = this.context;
      this.drawLand(colors);
      const trace = (points, lift) => {
        let drawing = false;
        let previous = null;
        points.forEach((border) => {
          const projected = this.projectVector(border.vector, lift);
          const jump = previous && Math.hypot(projected.x - previous.x, projected.y - previous.y) > this.radius * this.zoom * .24;
          if (projected.z <= .012 || jump) {
            drawing = false;
            previous = projected;
            return;
          }
          if (!drawing) context.moveTo(projected.x, projected.y);
          else context.lineTo(projected.x, projected.y);
          drawing = true;
          previous = projected;
        });
      };
      const strokeLines = (lines, style, width, alpha, shadowColor, shadowBlur) => {
        if (!lines.length) return;
        context.save();
        context.lineCap = "round";
        context.lineJoin = "round";
        context.strokeStyle = style;
        context.lineWidth = width;
        context.globalAlpha = alpha;
        context.shadowColor = shadowColor || "transparent";
        context.shadowBlur = shadowBlur || 0;
        context.beginPath();
        lines.forEach((line) => trace(line.points || line, colors.routeFocus ? 1.001 : 1.002));
        context.stroke();
        context.restore();
      };
      const borderAlpha = colors.borderAlpha || (this.variant === "observatory" ? .38 : .28);
      const borderWidth = document.documentElement.dataset.atlasMaterialPalette === "true"
        ? (colors.borderWidth || .7)
        : this.width < 520 ? .48 : .62;
      if (colors.routeFocus) {
        const focus = this.routeBorderGradient(colors);
        const borders = this.countryBorders;
        const dark = document.documentElement.dataset.theme === "dark";
        if (!dark) {
          context.save();
          context.translate(.18, .38);
          strokeLines(borders, colors.landLip, .55, .50);
          context.restore();
        }
        const widthScale = dark ? .7 : 1;
        const alphaScale = dark ? .5 : 1;
        strokeLines(borders, colors.border, .60 * widthScale, .70 * alphaScale);
        if (focus) strokeLines(borders, focus, borderWidth * widthScale, borderAlpha * alphaScale);
        const r = this.radius * this.zoom;
        const rim = context.createRadialGradient(this.centerX, this.centerY, 0, this.centerX, this.centerY, r);
        rim.addColorStop(0, colors.limb + "00");
        rim.addColorStop(.54, colors.limb + "04");
        rim.addColorStop(.84, colors.limb + "30");
        rim.addColorStop(.95, colors.limb + "43");
        rim.addColorStop(.982, colors.limb + "16");
        rim.addColorStop(.996, colors.rimLight + "32");
        rim.addColorStop(1, colors.rimLight + "91");
        context.fillStyle = rim;
        context.fillRect(this.centerX - r, this.centerY - r, r * 2, r * 2);
        return;
      }
      strokeLines(this.boundaryLines, colors.border, borderWidth, borderAlpha);
      if (this.variant !== "observatory") return;
      const route = ROUTES[this.route] || ROUTES.auto;
      const activeKeys = this.annotationFilter ? Array.from(this.annotationFilter) : route.nodes;
      const activeCountryIds = new Set(activeKeys.map((key) => LOCATIONS[key] && LOCATIONS[key].countryId).filter(Boolean));
      const activeLines = this.targetBoundaryLines.filter((line) => activeCountryIds.has(line.countryId));
      // A diffused pass gives the active countries a little depth; the crisp
      // pass keeps borders legible at the close-up measurement zoom.
      strokeLines(activeLines, colors.borderGlow, this.width < 520 ? 2.6 : 3.4, .24, colors.borderGlow, this.cameraMoving ? 4 : 9);
      strokeLines(activeLines, colors.borderHot, this.width < 520 ? .82 : 1.05, .72);
    }

    canAnimateTraffic() {
      return this.trafficActive && (document.documentElement.dataset.atlasMaterialPalette !== "true" ||
        (this.connected && this.connectionPhase === "CONNECTED"));
    }

    drawRoutes(colors, time, drawPackets = true) {
      this.routeHitSegments = [];
      if (colors.routeFocus) this.markerScale = new Map();
      const links = this.routeLinks();
      this.drawTrafficLines(links, colors);
      if (drawPackets && this.canAnimateTraffic()) this.drawTraffic(links, time || performance.now());
      return links;
    }

    isLocationAvailable(key) {
      if (this.activeRouteNodeKeys().includes(key) && LOCATIONS[key]) return true;
      if (key === "moscow" || key === "spb") return false;
      return this.availableLocationKeys.has(key);
    }

    routeLinks() {
      const activeNodes = this.activeRouteNodeKeys().filter((key) => this.isLocationAvailable(key) && LOCATIONS[key]);
      const chain = this.userLocation ? ["user", ...activeNodes] : activeNodes;
      const links = [];
      for (let i = 0; i + 1 < chain.length; i++) {
        links.push([chain[i], chain[i + 1]]);
      }
      return links;
    }

    drawTrafficLines(links, colors) {
      const context = this.context;
      const dark = document.documentElement.dataset.theme === "dark";
      this.trafficStreams().filter(stream => this.selectedTrafficFlow == null || stream.id === this.selectedTrafficFlow).forEach(stream => {
        const directed = stream.reverse ? links.slice().reverse().map(link => [link[1], link[0]]) : links;
        directed.forEach(([fromKey, toKey]) => {
          const points = [];
          const steps = stream.particle ? 32 : 80;
          for (let i = 0; i <= steps; i++) {
            points.push(this.projectLanePoint(fromKey, toKey, i / steps, stream.lane));
          }
          if (stream.particle) {
            const scale = clamp(points[0].span / 20, .58, 1);
            for (const key of [fromKey, toKey]) {
              this.markerScale.set(key, Math.min(this.markerScale.get(key) || 1, scale));
            }
          }
          const emphasized = this.selectedTrafficFlow === stream.id;

          context.save();
          context.beginPath();
          points.forEach((point, i) => {
            if (point.z <= -.02) return;
            if (!i || points[i - 1].z <= -.02) context.moveTo(point.x, point.y);
            else context.lineTo(point.x, point.y);
          });
          context.lineCap = context.lineJoin = "round";
          if (stream.particle) {
            const live = this.canAnimateTraffic();
            // The canvas transform already accounts for display density.
            if (colors.lineEdgeAlpha) {
              context.strokeStyle = "#FFFFFF";
              context.globalAlpha = colors.lineEdgeAlpha;
              context.lineWidth = 3;
              context.stroke();
            }
            context.globalAlpha = live ? 1 : .58;
            context.strokeStyle = stream.color;
            context.shadowColor = live ? stream.glow : "transparent";
            context.shadowBlur = live && dark ? 4 : 0;
            context.lineWidth = 1.8;
            context.stroke();
          } else {
            context.strokeStyle = stream.color;
            context.globalAlpha = emphasized ? .32 : dark ? .20 : .14;
            context.lineWidth = emphasized ? 3.8 : 2.4;
            context.shadowBlur = 0;
            context.stroke();

            const sheen = context.createLinearGradient(points[0].x, points[0].y, points[80].x, points[80].y);
            sheen.addColorStop(0, stream.color);
            sheen.addColorStop(.22, stream.color);
            sheen.addColorStop(.5, stream.bright);
            sheen.addColorStop(.78, stream.color);
            sheen.addColorStop(1, stream.color);
            context.strokeStyle = sheen;
            context.globalAlpha = 1;
            context.lineWidth = emphasized ? 2.0 : 1.3;
            context.stroke();

            if (emphasized) {
              context.globalAlpha = .90;
              context.strokeStyle = "#FFFFFF";
              context.lineWidth = 0.7;
              context.shadowBlur = 0;
              context.stroke();
            }
          }
          context.restore();

          for (let i = 1; i < points.length; i++) {
            const a = points[i - 1], b = points[i];
            if (a.z <= -.02 || b.z <= -.02) continue;
            this.routeHitSegments.push({ stream: stream.id, a, b });
            this.routeSegments.push({ ax: a.x, ay: a.y, bx: b.x, by: b.y,
              left: Math.min(a.x, b.x), top: Math.min(a.y, b.y),
              right: Math.max(a.x, b.x), bottom: Math.max(a.y, b.y) });
          }
        });
      });
    }

    drawTraffic(links, time) {

      if (!links.length) {
        // Without the location opt-in there is no truthful origin point for a
        // route line. Pulse the confirmed exit instead of inventing a source.
        const exit = this.activeRouteNodeKeys().find((key) => this.isLocationAvailable(key));
        if (!exit) return;
        const point = this.projectLocation(LOCATIONS[exit], 1.018);
        if (point.z <= .015) return;
        const context = this.context;
        this.trafficStreams().forEach((stream, index) => {
          if (this.selectedTrafficFlow != null && stream.id !== this.selectedTrafficFlow) return;
          const phase = this.reducedMotion.matches ? .5 : ((time - this.trafficStartedAt) / (stream.duration * 2) + stream.phase) % 1;
          const orbit = 9 + index * 5;
          context.save(); context.globalAlpha = .22; context.beginPath(); context.arc(point.x, point.y, orbit, 0, TAU);
          context.strokeStyle = stream.color; context.lineWidth = 1; context.stroke(); context.restore();
          for (let packet = 0; packet < (this.reducedMotion.matches ? 1 : 4); packet++) {
            const angle = (phase + packet / 4) * TAU;
            this.drawTrafficDot(point.x + Math.cos(angle) * orbit, point.y + Math.sin(angle) * orbit, stream, packet === 0, .82);
          }
        });
        return;
      }

      const elapsed = Math.max(0, time - this.trafficStartedAt);
      const trafficFade = Math.min(1, elapsed / 280);
      this.trafficStreams().filter(stream => this.selectedTrafficFlow == null || stream.id === this.selectedTrafficFlow).forEach(stream => {
        const directed = stream.reverse ? links.slice().reverse().map(link => [link[1], link[0]]) : links;
        const count = this.reducedMotion.matches ? 1 : 5;
        for (let packet = 0; packet < count; packet++) {
          const position = this.reducedMotion.matches ? directed.length * .52 : ((elapsed / (stream.duration * directed.length) + packet / count + stream.phase) % 1) * directed.length;
          const linkIndex = Math.min(directed.length - 1, Math.floor(position)), amount = position - linkIndex;
          const [fromKey, toKey] = directed[linkIndex], point = this.projectLanePoint(fromKey, toKey, amount, stream.lane);
          if (point.z <= -.02) continue;
          if (!this.reducedMotion.matches && packet === 0) this.drawTrafficTrail(directed, position, stream, trafficFade);
          const size = stream.particle ? clamp(point.span / 34, .46, 1) : 1;
          this.drawTrafficDot(point.x, point.y, stream, packet % 4 === 0, trafficFade, size * (.84 + (packet % 3) * .10));
        }
      });
    }

    trafficStreams() {
      if (document.documentElement.dataset.atlasPalette === "android") {
        const colors = this.colors();
        const style = id => ({
          id, color: colors[id], bright: colors[id + "Hot"] || colors[id], particle: colors.particle,
          // 0.12 opacity rounded to the nearest 8-bit alpha.
          glow: colors.particle && (colors.trafficGlow ? colors[id] + "1F" : "transparent")
        });
        return [
          { ...style("upload"), lane: -1, duration: 3400, phase: 0 },
          { ...style("download"), lane: 0, duration: 3000, phase: .34, reverse: true },
          { ...style("control"), lane: 1, duration: 3800, phase: .68 },
        ];
      }
      return document.documentElement.dataset.theme === "dark" ? [
        { id: "upload", color: "#FF7798", bright: "#FFE2EA", lane: -1, duration: 3400, phase: 0 },
        { id: "download", color: "#FFCE55", bright: "#FFF4CB", lane: 0, duration: 3000, phase: .34, reverse: true },
        { id: "control", color: "#AF8CFF", bright: "#EFE5FF", lane: 1, duration: 3800, phase: .68 }
      ] : [
        { id: "upload", color: "#FF5278", bright: "#FFCDDD", lane: -1, duration: 3400, phase: 0 },
        { id: "download", color: "#F6AD11", bright: "#FFE9A6", lane: 0, duration: 3000, phase: .34, reverse: true },
        { id: "control", color: "#824BFF", bright: "#D9C5FF", lane: 1, duration: 3800, phase: .68 }
      ];
    }

    projectLanePoint(fromKey, toKey, amount, lane, ground = false) {
      const fromLocation = fromKey === "user" ? this.userLocation : LOCATIONS[fromKey];
      const toLocation = toKey === "user" ? this.userLocation : LOCATIONS[toKey];
      if (!fromLocation || !toLocation) return { x: 0, y: 0, z: -1, lift: 1 };
      const from = vector(fromLocation.lat, fromLocation.lon), to = vector(toLocation.lat, toLocation.lon);
      const omega = Math.acos(clamp(dot(from, to), -1, 1));
      const bell = Math.sin(amount * Math.PI);
      const mid = normalize(slerp(from, to, amount));

      if (ground) {
        const point = this.projectVector(mid, 1.002);
        return { x: point.x, y: point.y, z: point.z, lift: 1.002, bell };
      }

      const canonicalForward = String(fromKey) <= String(toKey);
      if (document.documentElement.dataset.atlasMaterialPalette === "true") {
        // A shared upward bow tapers to zero at both projected marker centers.
        // Orient by screen position, independently of packet direction or server ID.
        const a = this.projectVector(from, 1.008);
        const b = this.projectVector(to, 1.008);
        const dx = b.x - a.x, dy = b.y - a.y;
        const span = Math.hypot(dx, dy);
        const point = this.projectVector(mid, 1.008);
        const arch = 4 * amount * (1 - amount);
        const gap = Math.min(span * .205, 8);
        const height = Math.min(span * .25, 30) - lane * gap;
        // A near-vertical route bows sideways to keep the lanes separated.
        const normal = (dx === 0 ? (canonicalForward ? 1 : -1) : Math.sign(dx)) / Math.max(span, .001);
        point.x += arch * height * dy * normal;
        point.y -= arch * height * dx * normal;
        point.span = span;
        return point;
      }
      const rawCross = canonicalForward ? cross(from, to) : cross(to, from);
      const crossLen = Math.hypot(rawCross.x, rawCross.y, rawCross.z);
      const side = crossLen > 1e-5
        ? { x: rawCross.x / crossLen, y: rawCross.y / crossLen, z: rawCross.z / crossLen }
        : { x: 0, y: 1, z: 0 };

      const laneVal = lane || 0;
      const shortBoost = clamp((0.20 - omega) / 0.16, 0, 1);
      const peakAltitude = clamp(0.024 + omega * 0.13, 0.028, 0.135);
      const lift = 1.012 + bell * peakAltitude;
      const baseLateral = clamp(0.024 + omega * 0.020, 0.024, 0.038);
      const lateral = bell * laneVal * (baseLateral + shortBoost * 0.038);
      const p3d = {
        x: mid.x * lift + side.x * lateral,
        y: mid.y * lift + side.y * lateral,
        z: mid.z * lift + side.z * lateral,
      };
      const point = this.projectVector(p3d, 1);
      return { x: point.x, y: point.y, z: point.z, lift, bell };
    }

    drawTrafficTrail(links, position, stream, fade = 1) {
      const points = [];
      for (let step = 10; step >= 0; step--) {
        const sample = position - .105 * step / 10;
        if (sample < 0 || sample >= links.length) continue;
        const index = Math.floor(sample), [from, to] = links[index];
        points.push(this.projectLanePoint(from, to, sample - index, stream.lane));
      }
      const context = this.context; context.save(); context.lineCap = context.lineJoin = "round"; context.shadowColor = stream.glow || stream.color;
      context.shadowBlur = stream.glow === "transparent" ? 0 : 2;
      for (let i = 1; i < points.length; i++) { const a = points[i-1], b = points[i]; if (a.z <= -.02 || b.z <= -.02) continue; const intensity = i / (points.length - 1); context.beginPath(); context.moveTo(a.x, a.y); context.lineTo(b.x, b.y); context.globalAlpha = intensity * .72 * fade; context.strokeStyle = intensity > .7 ? stream.bright : stream.color; context.lineWidth = .42 + intensity * .82; context.stroke(); }
      context.restore();
    }

    drawTrafficDot(x, y, stream, head, alpha = 1, size = 1) {
      this.trafficSprites ||= new Map();
      const key = stream.color + "|" + stream.bright + "|" + stream.particle + "|" + head;
      let sprite = this.trafficSprites.get(key);
      if (!sprite) {
        sprite = document.createElement("canvas"); sprite.width = sprite.height = 48;
        const paint = sprite.getContext("2d"); paint.scale(2, 2); const radius = head ? 2.05 : 1.55;
        if (stream.particle) {
          paint.shadowColor = stream.glow;
          paint.shadowBlur = stream.glow === "transparent" ? 0 : 4;
          paint.beginPath();
          paint.arc(12, 12, radius + .25, 0, TAU);
          paint.fillStyle = stream.particle;
          paint.fill();
          paint.shadowBlur = 0;
          paint.shadowColor = "transparent";
          paint.strokeStyle = stream.color;
          paint.lineWidth = .75;
          paint.stroke();
        } else {
        const halo = paint.createRadialGradient(12, 12, .5, 12, 12, 4.8); halo.addColorStop(0, stream.color + "58"); halo.addColorStop(1, stream.color + "00"); paint.fillStyle = halo; paint.fillRect(4, 4, 16, 16);
        const sphere = paint.createRadialGradient(11.2, 11.0, .1, 12, 12, radius); sphere.addColorStop(0, "#FFFFFF"); sphere.addColorStop(.32, stream.bright); sphere.addColorStop(1, stream.color);
        paint.beginPath(); paint.arc(12, 12, radius, 0, TAU); paint.fillStyle = sphere; paint.shadowColor = stream.color; paint.shadowBlur = head ? 2.8 : 1.6; paint.fill();
        if (head) { paint.beginPath(); paint.arc(11.4, 11.0, .4, 0, TAU); paint.fillStyle = "#FFFFFF"; paint.fill(); }
        }
        this.trafficSprites.set(key, sprite);
      }
      this.context.globalAlpha = alpha; this.context.drawImage(sprite, x - 12 * size, y - 12 * size, 24 * size, 24 * size); this.context.globalAlpha = 1;
    }

    findTrafficLineAt(pointer, tolerance) {
      let closest = tolerance, flow = null;
      this.routeHitSegments.forEach(segment => { const dx = segment.b.x - segment.a.x, dy = segment.b.y - segment.a.y; const t = clamp(((pointer.x - segment.a.x) * dx + (pointer.y - segment.a.y) * dy) / Math.max(.001, dx * dx + dy * dy), 0, 1); const distance = Math.hypot(pointer.x - segment.a.x - dx * t, pointer.y - segment.a.y - dy * t); if (distance < closest) { closest = distance; flow = segment.stream; } });
      return flow;
    }

    selectTrafficFlow(flow) {
      this.selectedTrafficFlow = ["upload", "download", "control"].includes(flow) ? flow : null;
      this.start();
    }

    activeRouteNodeKeys() {
      let baseNodes;
      if (this.route === "auto") {
        if (this.autoExitRouteKey && ROUTES[this.autoExitRouteKey]) baseNodes = ROUTES[this.autoExitRouteKey].nodes;
        else {
          const key = this.autoExitCountry?.toLowerCase();
          baseNodes = key && this.availableLocationKeys.has(key) ? [key] : [];
        }
      } else {
        baseNodes = ROUTES[this.route].nodes;
      }
      if (!baseNodes.length || !this.routeHops.length) return baseNodes;
      const hops = this.routeHops.filter((hop) => LOCATIONS[hop] && !baseNodes.includes(hop));
      return hops.length ? [...hops, ...baseNodes] : baseNodes;
    }

    activeRouteDefinition() {
      if (this.route === "auto") {
        if (this.autoExitRouteKey && ROUTES[this.autoExitRouteKey]) return ROUTES[this.autoExitRouteKey];
        if (this.connected) return null;
      }
      return ROUTES[this.route] || null;
    }

    drawNode(key, location, colors, kind) {
      const active = kind === "user" || this.activeRouteNodeKeys().includes(key);
      if (this.connected && kind !== "user" && !active) return;
      const context = this.context;
      const projected = this.projectLocation(location, 1.008);
      this.projectedNodes[key] = projected;
      if (projected.z <= 0.015) return;
      const hovered = this.hovered === key;
      if (window.DeyttAtlasBridge) {
        const materialPalette = document.documentElement.dataset.atlasMaterialPalette === "true";
        if (materialPalette && !active && this.findTrafficLineAt(projected, 5)) return;
        const isUser = kind === "user";
        let fill = materialPalette ? colors.node : "#60A5FA";
        let stroke = materialPalette ? colors.border : null;
        let radius = 2.6;
        let blur = 3;
        if (hovered) {
          fill = materialPalette ? colors.node : "#FFFFFF";
          stroke = materialPalette ? colors.borderHot : "#FFFFFF";
          radius = 4.2;
          blur = 6;
        } else if (isUser) {
          fill = materialPalette ? colors.routeHot : "#38BDF8";
          stroke = materialPalette ? colors.node : "#BAE6FD";
          radius = 3.4;
          blur = 4;
        } else if (active) {
          fill = materialPalette ? colors.nodeCore : "#10B981";
          stroke = materialPalette ? colors.routeHot : "#6EE7B7";
          radius = 3.6;
          blur = 5;
        }
        const scale = materialPalette ? this.markerScale?.get(key) || 1 : 1;
        radius *= scale;
        blur *= scale;
        context.save();
        if (active || hovered) {
          context.beginPath();
          context.arc(projected.x, projected.y, 7 * scale, 0, TAU);
          if (materialPalette) context.globalAlpha = .23;
          context.fillStyle = materialPalette
            ? hovered ? colors.nodeHoverHalo : isUser ? colors.nodeUserHalo : colors.nodeHalo
            : hovered ? "rgba(255,255,255,0.22)" : isUser ? "rgba(56,189,248,0.24)" : "rgba(16,185,129,0.26)";
          context.fill();
        }
        context.beginPath();
        context.arc(projected.x, projected.y, radius, 0, TAU);
        if (materialPalette) context.globalAlpha = 1;
        context.fillStyle = fill;
        context.shadowColor = materialPalette ? colors.nodeHalo : fill;
        context.shadowBlur = blur;
        context.fill();
        if (stroke) {
          context.beginPath();
          context.arc(projected.x, projected.y, radius, 0, TAU);
          context.shadowBlur = 0;
          context.strokeStyle = stroke;
          context.lineWidth = 1.0;
          context.stroke();
        }
        context.restore();
        return;
      }
      const outer = active || hovered ? (hovered ? 12 : 8) : 0;
      if (outer) {
        context.beginPath();
        context.arc(projected.x, projected.y, outer, 0, TAU);
        context.fillStyle = kind === "user" ? "rgba(117,216,255,.16)" : "rgba(83,101,246,.08)";
        context.fill();
        context.globalAlpha = 1;
      }
      context.beginPath();
      const radius = hovered ? 5 : active ? 4.1 : 3.2;
      context.arc(projected.x, projected.y, radius, 0, TAU);
      context.fillStyle = kind === "user" ? colors.routeHot : active || hovered ? colors.nodeCore : "#60A5FA";
      context.shadowColor = kind === "user" ? colors.routeHot : active || hovered ? colors.nodeCore : "rgba(96,165,250,0.45)";
      context.shadowBlur = hovered ? 9 : active ? 6 : 3;
      context.fill();
      context.shadowBlur = 0;
      if (active || hovered) {
        context.beginPath();
        context.arc(projected.x, projected.y, radius, 0, TAU);
        context.lineWidth = 1.15;
        context.strokeStyle = kind === "user" ? colors.node : colors.routeHot;
        context.stroke();
      } else if (kind !== "user") {
        context.beginPath();
        context.arc(projected.x, projected.y, radius, 0, TAU);
        context.lineWidth = 0.9;
        context.strokeStyle = "rgba(147, 197, 253, 0.75)";
        context.stroke();
      }
    }

    drawLabel(key, colors, occupied, side = 0) {
      const point = this.projectedNodes[key];
      if (!point || point.z <= .03) return;
      if (window.DeyttAtlasBridge && !this.isAndroidViewportAnchorVisible(point)) return;
      if (this.annotationFilter && key !== "user" && !this.annotationFilter.has(key)) return;
      const active = key === "user" || this.activeRouteNodeKeys().includes(key);
      if (this.connected && key !== "user" && !active) return;
      const autoCandidate = !this.connected && this.route === "auto" && ROUTES.auto.nodes.includes(key);
      if (!active && !autoCandidate && this.hovered !== key) return;
      const context = this.context;
      const location = key === "user" ? this.userLocation : LOCATIONS[key];
      const compact = this.width < 520;
      const glass = Boolean(window.DeyttAtlasBridge) && !colors.matte;
      const labelScale = this.options.labelScale || 1;
      const title = key === "user" ? (this.copy(location.city) || this.copy("ваша сеть")) : this.copy(location.city);
      const meta = key === "user" ? (location.country || this.copy("вход в сеть")) : location.code + " · " + this.copy(location.country);
      const titleFontSize = Math.round((compact ? 8.5 : 9.5) * labelScale);
      const metaFontSize = Math.round((compact ? 6.5 : 7.5) * labelScale);
      const inset = Math.round((compact ? 7 : 8) * labelScale);
      const height = Math.round((compact ? 25 : 28) * labelScale);
      const fontFamily = this.options.labelFontFamily || '"Segoe UI", sans-serif';
      const titleFont = (glass ? "550 " : "600 ") + titleFontSize + "px " + fontFamily;
      const metaFont = (glass ? "450 " : "500 ") + metaFontSize + "px " + fontFamily;
      context.save();
      context.font = titleFont;
      const titleWidth = context.measureText(title).width;
      context.font = metaFont;
      const width = Math.max(titleWidth, context.measureText(meta).width) + inset * 2;
      const preferredSide = colors.routeFocus ? side :
        this.connected && window.DeyttAtlasBridge ? (key === "user" ? 1 : -1) : 0;
      const gapX = Math.round(14 * labelScale);
      const gapY = Math.round((height / 2 + 10 * labelScale));
      const farY = Math.round((height + 16 * labelScale));
      // Compact, balanced 8-direction compass slots around the node.
      const alternatives = [
        { x: gapX, y: -gapY, align: "left" },
        { x: -gapX, y: -gapY, align: "right" },
        { x: gapX, y: gapY, align: "left" },
        { x: -gapX, y: gapY, align: "right" },
        { x: -width / 2, y: -farY, align: "left" },
        { x: -width / 2, y: farY, align: "left" },
        { x: gapX + Math.round(10 * labelScale), y: 0, align: "left" },
        { x: -(gapX + Math.round(10 * labelScale)), y: 0, align: "right" },
      ];
      const leaderCrossesRoute = (ax, ay, bx, by) => this.routeSegments.some(segment => {
        if (segment.ax == null) return false;
        const nearNode = (Math.hypot(segment.ax - ax, segment.ay - ay) < 10) ||
          (Math.hypot(segment.bx - ax, segment.by - ay) < 10);
        return !nearNode && segmentsIntersect(ax, ay, bx, by, segment.ax, segment.ay, segment.bx, segment.by);
      });
      const leaderCrossesLabel = (ax, ay, bx, by) => occupied.some(label =>
        segmentIntersectsRect(ax, ay, bx, by, label.left - 2, label.top - 2, label.left + label.width + 2, label.top + label.height + 2));
      const evalSlot = (index) => {
        const candidate = alternatives[index];
        const rawLeft = point.x + candidate.x - (candidate.align === "right" ? width : 0);
        const rawTop = point.y + candidate.y - height / 2;
        const candidateLeft = clamp(rawLeft, 8, Math.max(8, this.width - width - 8));
        const candidateTop = clamp(rawTop, 8, this.height - height - 8);
        const clamped = Math.abs(candidateLeft - rawLeft) > 2 || Math.abs(candidateTop - rawTop) > 2;
        const overlapsLabel = occupied.some(label =>
          candidateLeft < label.left + label.width + 4 && candidateLeft + width + 4 > label.left &&
          candidateTop < label.top + label.height + 4 && candidateTop + height + 4 > label.top);
        const coversPin = Object.values(this.projectedNodes).some(p => p.z > .03 &&
          p.x > candidateLeft - 4 && p.x < candidateLeft + width + 4 &&
          p.y > candidateTop - 4 && p.y < candidateTop + height + 4);
        const routeCrossings = this.routeSegments.reduce((count, segment) => count + Number(
          segment.left < candidateLeft + width + 3 && segment.right > candidateLeft - 3 &&
          segment.top < candidateTop + height + 3 && segment.bottom > candidateTop - 3), 0);
        const endX = clamp(point.x, candidateLeft + 4, candidateLeft + width - 4);
        const endY = clamp(point.y, candidateTop + 4, candidateTop + height - 4);
        // Test both directions: the next card can also obscure an earlier leader.
        if (colors.routeFocus && occupied.some(label =>
          segmentsIntersect(point.x, point.y, endX, endY, label.x, label.y, label.endX, label.endY) ||
          segmentIntersectsRect(label.x, label.y, label.endX, label.endY,
            candidateLeft - 2, candidateTop - 2, candidateLeft + width + 2, candidateTop + height + 2))) return null;
        if (colors.routeFocus && leaderCrossesLabel(point.x, point.y, endX, endY)) return null;
        const leaderCrossings = Number(leaderCrossesRoute(point.x, point.y, endX, endY)) +
          Number(!colors.routeFocus && leaderCrossesLabel(point.x, point.y, endX, endY));
        const dx = point.x - endX;
        const dy = point.y - endY;
        const oppositeSide = preferredSide > 0 ? candidateLeft < point.x + 4 :
          preferredSide < 0 && candidateLeft + width > point.x - 4;
        const clean = !coversPin && !overlapsLabel && routeCrossings === 0 && leaderCrossings === 0 && !clamped;
        const score = (coversPin ? 1e9 : 0) + (overlapsLabel ? 1e8 : 0) + leaderCrossings * 5e5 + routeCrossings * 1e5 +
          (oppositeSide ? CONNECTED_LABEL_SIDE_PENALTY : 0) + (clamped ? 2000 : 0) +
          dx * dx + dy * dy + (candidate.y > 0 ? 450 : 0);
        return { index, oppositeSide, left: candidateLeft, top: candidateTop, endX, endY, coversPin, overlapsLabel, leaderCrosses: leaderCrossings > 0, clean, score };
      };
      const previousPlacement = this.labelPlacements.get(key);
      const rotating = this.dragging || Math.hypot(this.velocityLon || 0, this.velocityLat || 0) > 0.25;
      let chosen = null;
      if (previousPlacement != null && previousPlacement >= 0 && previousPlacement < alternatives.length) {
        const prev = evalSlot(previousPlacement);
        if (prev && (colors.routeFocus ? prev.clean && !prev.oppositeSide :
          !prev.coversPin && !prev.overlapsLabel && (rotating || !prev.leaderCrosses))) chosen = prev;
      }
      if (!chosen) {
        let bestScore = Infinity;
        for (let index = 0; index < alternatives.length; index += 1) {
          const ev = evalSlot(index);
          if (!ev) continue;
          if (colors.routeFocus && ev.clean && !ev.oppositeSide) { chosen = ev; break; }
          if (ev.score < bestScore) { bestScore = ev.score; chosen = ev; }
        }
      }
      if (!chosen || chosen.coversPin || chosen.overlapsLabel) { context.restore(); return; }
      this.labelPlacements.set(key, chosen.index);
      const left = chosen.left;
      const top = chosen.top;
      const endX = chosen.endX;
      const endY = chosen.endY;
      context.beginPath();
      context.moveTo(point.x, point.y);
      context.lineTo(endX, endY);
      context.strokeStyle = key === "user" ? colors.node : active ? colors.borderHot : colors.border;
      context.lineWidth = 0.75;
      context.globalAlpha = active ? .55 : .3;
      context.stroke();

      occupied.push({ left, top, width, height, x: point.x, y: point.y, endX, endY });
      context.beginPath();
      context.roundRect(left, top, width, height, Math.round(7 * labelScale));
      const androidPalette = document.documentElement.dataset.atlasMaterialPalette === "true";
      const accent = colors.routeFocus ? colors.routeHot : COUNTRY_ACCENTS[key] || colors.routeHot || "#7AC6FF";
      if (glass && this.staticCanvas && this.staticCanvas.width) {
        const sourceX = this.staticCanvas.width / this.width;
        const sourceY = this.staticCanvas.height / this.height;
        context.save();
        context.clip();
        context.globalAlpha = 1;
        context.drawImage(this.staticCanvas, (left + width * .045) * sourceX, (top + height * .045) * sourceY,
          width * .91 * sourceX, height * .91 * sourceY, left, top, width, height);
        const tint = context.createLinearGradient(left, top, left, top + height);
        tint.addColorStop(0, "rgba(14,26,41,.68)");
        tint.addColorStop(.28, "rgba(10,22,37,.76)");
        tint.addColorStop(1, "rgba(7,17,30,.84)");
        context.fillStyle = tint;
        context.fillRect(left, top, width, height);
        context.restore();
        const rim = context.createLinearGradient(left, top, left + width, top + height);
        rim.addColorStop(0, "rgba(230,246,255,.46)");
        rim.addColorStop(.48, "rgba(169,202,231,.09)");
        rim.addColorStop(1, accent + (active || this.hovered === key ? "60" : "34"));
        context.strokeStyle = rim;
        context.globalAlpha = 1;
      } else {
        context.fillStyle = androidPalette ? colors.labelBg : "rgba(18, 18, 22, 0.84)";
        context.globalAlpha = 1;
        context.fill();
        context.strokeStyle = this.hovered === key ? (colors.borderHot || "#38BDF8") : active ? accent : androidPalette ? colors.labelBorder : "rgba(255,255,255,0.16)";
        context.globalAlpha = this.hovered === key ? .9 : active ? .55 : .8;
      }
      context.lineWidth = 0.75;
      context.stroke();

      context.textBaseline = "middle";
      context.textAlign = "left";
      context.fillStyle = glass ? "#F0F6FF" : (active || colors.matte) ? colors.label : colors.labelMuted;
      context.globalAlpha = 1;
      context.font = titleFont;
      context.fillText(title.toLowerCase(), left + inset, top + Math.round((compact ? 8.5 : 9.5) * labelScale));
      context.fillStyle = glass ? "#B9C9DC" : colors.labelMuted;
      context.font = metaFont;
      context.fillText(meta.toLowerCase(), left + inset, top + Math.round((compact ? 18 : 20) * labelScale));
      context.restore();
    }

    drawNodes(colors) {
      this.projectedNodes = {};
      LOCATION_ORDER.forEach((key) => {
        if (this.isLocationAvailable(key)) this.drawNode(key, LOCATIONS[key], colors, "server");
      });
      if (this.userLocation) this.drawNode("user", this.userLocation, colors, "user");
    }

    drawLabels(colors) {
      const occupied = [];
      if (colors.routeFocus) {
        const nodes = this.projectedNodes;
        const active = new Set(this.activeRouteNodeKeys());
        if (this.userLocation) active.add("user");
        const visible = Object.keys(nodes).filter(key => nodes[key].z > .03 &&
          this.isAndroidViewportAnchorVisible(nodes[key]) &&
          (key === "user" || !this.annotationFilter || this.annotationFilter.has(key)));
        const route = visible.filter(key => active.has(key)).sort((a,b) => nodes[a].x - nodes[b].x);
        // Place outer pins first. Their leaders point away from the route even on a reversed hop.
        if (route.length > 1) {
          this.drawLabel(route[0], colors, occupied, -1);
          this.drawLabel(route.at(-1), colors, occupied, 1);
          for (let i = 1; i < route.length - 1; i++) this.drawLabel(route[i], colors, occupied);
        } else if (route.length) this.drawLabel(route[0], colors, occupied);
        for (const key of visible) {
          if (!active.has(key) && (this.hovered === key || this.route === "auto")) this.drawLabel(key, colors, occupied);
        }
        return;
      }
      if (this.hovered) this.drawLabel(this.hovered, colors, occupied);
      if (this.userLocation && this.hovered !== "user") this.drawLabel("user", colors, occupied);
      LOCATION_ORDER.forEach((key) => {
        if (this.isLocationAvailable(key) && this.hovered !== key) this.drawLabel(key, colors, occupied);
      });
    }

    isAndroidViewportAnchorVisible(point) {
      return point.x >= 0 && point.x <= this.width && point.y >= 0 && point.y <= this.height;
    }

    renderStatic(colors) {
      const liveContext = this.context;
      const context = this.staticContext;
      this.context = context;
      try {
        context.clearRect(0, 0, this.width, this.height);
        this.drawSphere(colors);
        context.save();
        context.beginPath();
        const clipRadius = this.radius * this.zoom - (colors.routeFocus ? 0 : .5);
        if (clipRadius > 0) {
          context.arc(this.centerX, this.centerY, clipRadius, 0, TAU);
          context.clip();
          this.drawBorders(colors);
        }
        context.restore();
      } finally {
        this.context = liveContext;
      }
      this.staticDirty = false;
      this.staticRenderCount += 1;
    }

    overlaySignature(colors) {
      const root = document.documentElement;
      return JSON.stringify([
        this.staticRenderCount, this.width, this.height, this.pixelRatio,
        this.centerLon, this.centerLat, this.zoom, this.centerX, this.centerY, this.radius,
        root.dataset.theme, root.dataset.atlasPalette, root.dataset.atlasBackdrop, root.dataset.atlasMaterialPalette,
        this.root.classList.contains("is-backdrop-stage"), colors,
        this.variant, this.showcaseFocused, this.overviewMode, this.connected, this.canAnimateTraffic(), this.hovered,
        this.route, this.autoExitCountry, this.autoExitRouteKey,
        Array.from(this.availableLocationKeys).sort(), this.routeHops, this.userLocation, this.language,
        this.annotationFilter && Array.from(this.annotationFilter).sort(), this.selectedTrafficFlow,
        this.options.labelScale, this.options.labelFontFamily
      ]);
    }

    renderOverlayCache(colors, time) {
      const liveContext = this.context;
      try {
        this.context = this.routeOverlayContext;
        this.context.clearRect(0, 0, this.width, this.height);
        this.routeSegments = [];
        this.cachedRouteLinks = this.drawRoutes(colors, time, false);

        this.context = this.foregroundOverlayContext;
        this.context.clearRect(0, 0, this.width, this.height);
        this.drawNodes(colors);
        this.drawLabels(colors);
      } finally {
        this.context = liveContext;
      }
      this.overlayCacheSignature = this.overlaySignature(colors);
      this.overlayCacheBuildCount += 1;
    }

    render(time, paletteChange = false) {
      if (!this.width || (window.DeyttAtlasBridge && !this.viewportAnchor)) return;
      if (!this.visible || document.hidden || (this.nativeMap && this.root.classList.contains("is-backdrop-stage"))) {
        // Refresh the parked canvas without ticking the camera or restarting the loop.
        if (paletteChange && this.nativeMap && this.currentBasis) this.paintFrame(time, false);
        return;
      }
      const allowShowcase = (this.variant === "home" || this.variant === "showcase") &&
        !this.isBackdropStage && !this.reducedMotion.matches && !this.dragging;
      const inertiaActive = !this.dragging && Math.hypot(this.velocityLon || 0, this.velocityLat || 0) > 0.25;
      const idleActive = this.idleMotionStart > 0 && allowShowcase && !inertiaActive;
      const elapsed = this.lastFrame ? time - this.lastFrame : 16;
      // Step the slow showcase camera separately from the packet clock.
      const driftElapsed = time - (this.lastDriftFrame || 0);
      const holdDrift = this.nativeMap && idleActive && !this.staticDirty && !this.fastGeography &&
        driftElapsed >= 0 && driftElapsed < 1000 / 30 - 1;
      if (holdDrift && !this.canAnimateTraffic() && !this.connectionAnimationActive(time)) {
        this.start();
        return;
      }
      const delta = Math.min(48, elapsed);
      const dtSec = clamp(delta / 1000, 0.001, 0.05);
      this.lastFrameDelta = delta;
      this.lastFrame = time;
      const hasActiveRoute = this.connected || this.connectionAnimationActive(time) || this.routeLinks().length > 0;
      let nextIdleOffset = 0;
      let nextIdleLatOffset = 0;
      if (holdDrift) {
        nextIdleOffset = this.idleMotionOffset;
        nextIdleLatOffset = this.idleMotionLatOffset;
      } else if (idleActive) {
        this.lastDriftFrame = time;
        const ramp = Math.min(1, Math.max(0, (time - this.idleMotionStart) / 1400));
        const easeIn = ramp * ramp * (3 - 2 * ramp);
        if (hasActiveRoute) {
          const idleCycle = ((time - this.idleMotionStart) / 18000) * TAU;
          nextIdleOffset = Math.sin(idleCycle) * 5.2 * easeIn;
          nextIdleLatOffset = Math.sin(idleCycle * 0.5) * 1.8 * easeIn;
        } else {
          this.centerLon += 2.4 * easeIn * (this.nativeMap ? Math.min(48, driftElapsed) / 1000 : dtSec);
          this.targetLon = this.centerLon;
          this.staticDirty = true;
        }
      }
      if (Math.abs(nextIdleOffset - this.idleMotionOffset) > .001 || Math.abs(nextIdleLatOffset - (this.idleMotionLatOffset || 0)) > .001) this.staticDirty = true;
      this.idleMotionOffset = nextIdleOffset;
      this.idleMotionLatOffset = nextIdleLatOffset;
      const cameraMoving = idleActive || inertiaActive || this.dragging || Math.abs(this.targetZoom - this.zoom) > .006 || Math.abs(this.targetLon - this.centerLon) > .06 || Math.abs(this.targetLat - this.centerLat) > .06;
      this.cameraMoving = cameraMoving;
      // Static geography and route overlays stay cached; only packets change each frame.
      const previousLon = this.centerLon;
      const previousLat = this.centerLat;
      const previousZoom = this.zoom;
      if (inertiaActive) {
        this.centerLon += this.velocityLon * dtSec;
        const nextLat = this.centerLat + this.velocityLat * dtSec;
        if (nextLat <= -62 || nextLat >= 72) {
          this.centerLat = clamp(nextLat, -62, 72);
          this.velocityLat = 0;
        } else {
          this.centerLat = nextLat;
        }
        this.targetLon = this.centerLon;
        this.targetLat = this.centerLat;
        this.staticDirty = true;
        const decay = Math.exp(-dtSec * 1.45);
        this.velocityLon *= decay;
        this.velocityLat *= decay;
        if (Math.hypot(this.velocityLon, this.velocityLat) < 0.25) {
          this.velocityLon = 0;
          this.velocityLat = 0;
          this.resetIdleMotion();
        }
      }
      // Integrate drag and inertia directly; ease only discrete programmatic pans.
      const panBlend = this.reducedMotion.matches || this.dragging || inertiaActive ? 1 : 1 - Math.exp(-Math.max(1, delta) / PAN_EASE_MS);
      this.centerLon = mix(this.centerLon, this.targetLon, panBlend);
      this.centerLat = mix(this.centerLat, this.targetLat, panBlend);
      const zoomBlend = this.reducedMotion.matches ? 1 : 1 - Math.exp(-Math.max(1, delta) / ZOOM_EASE_MS);
      this.zoom = mix(this.zoom, this.targetZoom, zoomBlend);
      // The animation loop intentionally stops at these same visual
      // tolerances. Snap the final sub-pixel remainder now so the next hover
      // cannot wake the camera and force a needless geography redraw.
      if (Math.abs(this.targetLon - this.centerLon) < .01) this.centerLon = this.targetLon;
      if (Math.abs(this.targetLat - this.centerLat) < .01) this.centerLat = this.targetLat;
      if (Math.abs(this.targetZoom - this.zoom) < .002) this.zoom = this.targetZoom;
      if (Math.abs(this.centerLon - previousLon) > .0001 || Math.abs(this.centerLat - previousLat) > .0001) {
        this.staticDirty = true;
      } else if (Math.abs(this.zoom - previousZoom) > .0001 && (!this.staticCamera || Math.abs(this.zoom - this.staticCamera.zoom) > 0.25)) {
        this.staticDirty = true;
      }
      const cameraSettled = (!idleActive || (this.nativeMap && this.canAnimateTraffic())) && !this.dragging && !inertiaActive && Math.abs(this.targetLon - this.centerLon) <= .01 &&
        Math.abs(this.targetLat - this.centerLat) <= .01 && Math.abs(this.targetZoom - this.zoom) <= .002;
      if (this.nativeMap) {
        // Only the moving terrain is downsampled. Keep nodes and traffic native.
        const fast = this.dragging || inertiaActive || this.zoom !== this.targetZoom ||
          this.centerLon !== this.targetLon || this.centerLat !== this.targetLat;
        if (fast !== this.fastGeography) {
          this.fastGeography = fast;
          const ratio = fast ? Math.min(this.pixelRatio, ANDROID_GEOGRAPHY_PIXEL_RATIO_CAP) : this.pixelRatio;
          this.staticCanvas.width = Math.round(this.width * ratio);
          this.staticCanvas.height = Math.round(this.height * ratio);
          this.staticContext.setTransform(this.staticCanvas.width / this.width, 0, 0, this.staticCanvas.height / this.height, 0, 0);
          this.staticDirty = true;
        }
      }
      this.currentBasis = this.basis();
      this.paintFrame(time, cameraSettled);
      const cameraNeedsFrames = inertiaActive || Math.abs(this.targetLon - this.centerLon) > .01 || Math.abs(this.targetLat - this.centerLat) > .01 || Math.abs(this.targetZoom - this.zoom) > .002;
      const connectionAnim = this.connectionAnimationActive(time);
      if (cameraNeedsFrames || idleActive || ((connectionAnim || this.canAnimateTraffic()) &&
          !this.reducedMotion.matches && !window.deyttMapReducedMotion)) this.start();
    }

    paintFrame(time, cameraSettled) {
      // The Android pager forwards touches from a slot the size of the viewport anchor.
      if (window.DeyttAtlasBridge && this.viewportAnchor) {
        const fraction = this.radius * this.zoom / this.viewportAnchor.width;
        if (fraction !== this.reportedRadius) {
          this.reportedRadius = fraction;
          window.DeyttAtlasBridge.onGlobeRadius?.(fraction);
        }
      }
      this.context.clearRect(0, 0, this.width, this.height);
      const colors = this.colors();
      if (this.staticDirty) this.renderStatic(colors);
      this.context.drawImage(this.staticCanvas, 0, 0, this.width, this.height);
      if (!cameraSettled) {
        this.routeSegments = [];
        this.drawRoutes(colors, time);
        if (this.connectionAnimationActive(time)) this.drawConnectionAnimation(time);
        this.drawNodes(colors);
        this.drawLabels(colors);
      } else {
        const signature = this.overlaySignature(colors);
        if (signature !== this.overlayCacheSignature) this.renderOverlayCache(colors, time);
        this.context.drawImage(this.routeOverlayCanvas, 0, 0, this.width, this.height);
        const activeLinks = (this.cachedRouteLinks && this.cachedRouteLinks.length) ? this.cachedRouteLinks : (this.cachedRouteLinks = this.routeLinks());
        if (this.canAnimateTraffic()) this.drawTraffic(activeLinks, time || performance.now());
        if (this.connectionAnimationActive(time)) this.drawConnectionAnimation(time);
        this.context.drawImage(this.foregroundOverlayCanvas, 0, 0, this.width, this.height);
      }
      this.renderCount += 1;
    }

    resetIdleMotion() {
      if (this.idleMotionTimer) window.clearTimeout(this.idleMotionTimer);
      if (this.idleFrameTimer) window.clearTimeout(this.idleFrameTimer);
      this.idleMotionTimer = 0;
      this.idleFrameTimer = 0;
      if (this.idleMotionOffset) {
        this.centerLon += this.idleMotionOffset;
        this.targetLon += this.idleMotionOffset;
        this.idleMotionOffset = 0;
        this.staticDirty = true;
      }
      if (this.idleMotionLatOffset) {
        this.centerLat += this.idleMotionLatOffset;
        this.targetLat += this.idleMotionLatOffset;
        this.idleMotionLatOffset = 0;
        this.staticDirty = true;
      }
      this.idleMotionStart = 0;
      if (window.DeyttAtlasBridge) return;
      const allowShowcase = this.variant === "home" || this.variant === "showcase";
      if (!allowShowcase || this.isBackdropStage || this.reducedMotion.matches || !this.visible || document.hidden) return;
      this.idleMotionTimer = window.setTimeout(() => {
        this.idleMotionTimer = 0;
        if (!allowShowcase || this.isBackdropStage || this.dragging || this.reducedMotion.matches || !this.visible || document.hidden) return;
        this.idleMotionStart = performance.now();
        this.start();
      }, 2500);
    }

    start() {
      if (!this.frame && this.visible && !document.hidden) this.frame = requestAnimationFrame((time) => {
        this.frame = 0;
        this.render(time);
      });
    }

    updateHover(pointer) {
      let nearest = null;
      let nearestDistance = 30;
      Object.keys(this.projectedNodes).forEach((key) => {
        const point = this.projectedNodes[key];
        if (!point || point.z <= 0.015) return;
        const distance = Math.hypot(point.x - pointer.x, point.y - pointer.y);
        if (distance < nearestDistance) { nearest = key; nearestDistance = distance; }
      });
      this.setHovered(nearest);
    }

    setHovered(key) {
      if (this.hovered === key) return;
      this.hovered = key;
      this.canvas.style.cursor = key ? "pointer" : this.dragging ? "grabbing" : "grab";
      // Hover invalidates only the foreground overlay, not the high-DPI geography.
      if (this.tooltip) this.tooltip.hidden = true;
      this.start();
    }

    setRoute(key, announce) {
      this.requestedRoute = key;
      if (!ROUTES[key]) return;
      this.resetIdleMotion();
      if (this.variant === "showcase" && announce !== false) this.showcaseFocused = true;
      const routeChanged = !this.routeInitialized || this.route !== key;
      this.route = key;
      this.routeInitialized = true;
      this.labelPlacements.clear();
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.staticDirty = true;
      this.root.querySelectorAll("[data-atlas-route]").forEach(function (button) {
        const active = button.dataset.atlasRoute === key;
        button.classList.toggle("is-active", active);
        button.setAttribute("aria-pressed", String(active));
      });
      const route = ROUTES[key];
      this.renderRouteCopy();
      if (routeChanged) this.focusRoute();
      if (announce !== false) this.root.dispatchEvent(new CustomEvent("deytt:route-change", { detail: { key: key, route: route } }));
      this.start();
    }

    copy(value) {
      if (this.language !== "en" || !value) return value || "";
      return EN_COPY[String(value).toLowerCase()] || value;
    }

    renderRouteCopy() {
      const source = ROUTES[this.route] || ROUTES.auto;
      const route = this.language === "en" ? (EN_ROUTES[this.route] || { ...source, title: this.copy(source.title) }) : source;
      const title = this.root.querySelector("[data-atlas-title]");
      const eyebrow = this.root.querySelector("[data-atlas-eyebrow]");
      const description = this.root.querySelector("[data-atlas-description]");
      const steps = this.root.querySelector("[data-atlas-steps]");
      if (title) title.textContent = route.title.toLowerCase();
      if (eyebrow) eyebrow.textContent = route.eyebrow.toLowerCase();
      if (description) description.textContent = route.description.toLowerCase();
      if (steps) {
        steps.innerHTML = route.steps.map(function (step, index) {
          const arrow = index ? '<span class="atlas-step__arrow" aria-hidden="true">→</span>' : "";
          return arrow + '<span class="atlas-step"><b>' + step[0].toLowerCase() + '</b><small>' + step[1].toLowerCase() + '</small></span>';
        }).join("");
        steps.setAttribute("aria-label", route.steps.map(function (step) { return step.join(" — "); }).join(" → "));
      }
      const mapLabel = this.language === "en"
        ? "Interactive globe. Route: " + route.title + ". Drag to rotate; pinch to zoom. Choose a route from the list below.".toLowerCase()
        : "интерактивный глобус: маршрут «" + route.title + "». проведите пальцем, чтобы повернуть; сведите или разведите два пальца, чтобы изменить масштаб. маршрут выбирается в списке ниже.";
      this.canvas.setAttribute("aria-label", mapLabel);
    }

    setLanguage(language) {
      const nextLanguage = language === "en" ? "en" : "ru";
      if (this.language !== nextLanguage) this.labelPlacements.clear();
      this.language = nextLanguage;
      document.documentElement.lang = this.language;
      document.title = (this.language === "en" ? "DEYTT network map" : "Карта сети DEYTT").toLowerCase();
      const hint = this.root.querySelector(".network-atlas__hint");
      const loader = this.root.querySelector(".network-atlas__loader");
      if (hint) hint.textContent = (this.language === "en" ? "drag · pinch to zoom" : "потяните · два пальца — масштаб").toLowerCase();
      if (loader) loader.textContent = (this.language === "en" ? "Loading map" : "Загружаю карту").toLowerCase();
      this.renderRouteCopy();
      this.staticDirty = true;
      this.start();
    }

    setAnnotationFilter(keys) {
      this.annotationFilter = keys == null ? null : new Set(keys);
      this.start();
    }

    setRouteHops(hops) {
      const next = (Array.isArray(hops) ? hops : [])
        .map((key) => String(key || "").trim().toLowerCase())
        .filter((key) => Boolean(key) && Boolean(LOCATIONS[key]));
      if (JSON.stringify(this.routeHops) === JSON.stringify(next)) return;
      this.routeHops = next;
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.labelPlacements.clear();
      this.focusRoute();
      this.staticDirty = true;
      this.start();
    }

    setAvailableLocations(keys) {
      const normalized = (Array.isArray(keys) ? keys : []).map((key) => String(key).toLowerCase());
      this.requestedAvailableLocationKeys = normalized;
      const filtered = this.topologyLoaded
        ? normalized.filter((key) => LOCATION_ORDER.includes(key))
        : normalized;
      const next = new Set(filtered);
      const changed = next.size !== this.availableLocationKeys.size || Array.from(next).some((key) => !this.availableLocationKeys.has(key));
      if (!changed) return;
      this.availableLocationKeys = next;
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.labelPlacements.clear();
      this.focusRoute();
      this.staticDirty = true;
      this.start();
    }

    setUserLocation(latitude, longitude, details) {
      const previousLocation = this.userLocation;
      const nextLocation = latitude == null || longitude == null ? null : {
        lat: clamp(Number(latitude), -85, 85),
        lon: ((Number(longitude) + 540) % 360) - 180,
        city: details && details.city,
        country: details && details.country,
        custom: !!details?.custom
      };
      if (JSON.stringify(this.userLocation) === JSON.stringify(nextLocation)) return;
      this.userLocation = nextLocation;
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.labelPlacements.clear();
      // The first origin fix (or an explicit removal) may change the useful
      // framing. Later IP-location refreshes update the endpoint in place so
      // a small geolocation correction cannot make the whole atlas jump.
      if (previousLocation == null || nextLocation == null || previousLocation.custom || nextLocation.custom) this.focusRoute();
      this.staticDirty = true;
      this.start();
    }

    setAutoExitCountry(countryCode) {
      this.requestedAutoExitCountry = countryCode;
      const nextCountry = String(countryCode || "").toUpperCase();
      const nextKey = this.availableLocationKeys.has(nextCountry.toLowerCase())
        ? nextCountry
        : null;
      if (this.autoExitCountry === nextKey) return;
      this.autoExitCountry = nextKey;
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.staticDirty = true;
      this.start();
    }

    setActiveAutoRoute(routeKey) {
      this.requestedAutoRouteKey = routeKey;
      const requestedKey = String(routeKey || "").toLowerCase();
      const nextRouteKey = (requestedKey === "ru-de" || this.availableLocationKeys.has(requestedKey))
        ? requestedKey
        : null;
      if (this.autoExitRouteKey === nextRouteKey) return;
      this.autoExitRouteKey = nextRouteKey;
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      if (this.route === "auto" && nextRouteKey) {
        if (this.connectionIsAuto && this.connectionPhase === "CONNECTED") this.connectionBurstAt = performance.now();
        this.focusRoute();
      }
      // Egress metadata changes the active endpoint, never the user's camera
      // after an active route is selected. The first active route update frames
      // the actual path; later country corrections only refresh its marker.
      this.staticDirty = true;
      this.start();
    }

    setTrafficActive(active) {
      const next = Boolean(active);
      if (this.trafficActive === next) return;
      this.trafficActive = next;
      if (next) {
        if (!this.trafficStartedAt) this.trafficStartedAt = performance.now();
        this.overlayCacheSignature = "";
      } else {
        this.trafficStartedAt = 0;
      }
      this.start();
    }

    setConnected(active) {
      const next = Boolean(active);
      if (this.connected === next) return;
      this.connected = next;
      if (document.documentElement.dataset.atlasMaterialPalette === "true") this.staticDirty = true;
      if (!next) {
        this.autoExitCountry = null;
        this.autoExitRouteKey = null;
      }
      this.labelPlacements.clear();
      this.overlayCacheSignature = "";
      this.cachedRouteLinks = null;
      this.start();
    }

    setConnectionPhase(phase, isAuto, targetRoute) {
      const nextPhase = String(phase || "IDLE");
      const wasConnecting = this.connectionPhase === "STARTING" || this.connectionPhase === "CHECKING";
      const isNowConnected = nextPhase === "CONNECTED";
      if (isNowConnected && wasConnecting) {
        this.connectionBurstAt = performance.now();
      }
      this.connectionPhase = nextPhase;
      this.connectionIsAuto = Boolean(isAuto);
      this.connectionTargetRoute = targetRoute || null;
      if (nextPhase === "STARTING" || nextPhase === "CHECKING") {
        if (!this.connectionPhaseStartedAt || !wasConnecting) {
          this.connectionPhaseStartedAt = performance.now();
        }
      } else {
        this.connectionPhaseStartedAt = 0;
      }
      this.start();
    }

    connectionAnimationActive(time) {
      const now = time || performance.now();
      if (this.root.classList.contains("is-backdrop-stage")) return false;
      if (this.connectionPhase === "STARTING" || this.connectionPhase === "CHECKING") return true;
      if (this.connectionBurstAt && (now - this.connectionBurstAt < 800)) return true;
      return false;
    }

    drawConnectionAnimation(time) {
      const context = this.context;
      const androidPalette = document.documentElement.dataset.atlasMaterialPalette === "true";
      const colors = androidPalette ? this.colors() : null;
      const countryAccents = androidPalette && colors.countryAccents ? colors.countryAccents : COUNTRY_ACCENTS;
      const phase = this.connectionPhase;
      const isAuto = this.connectionIsAuto;
      const elapsed = time - (this.connectionPhaseStartedAt || time);
      const userLoc = this.userLocation;
      const reduce = this.reducedMotion.matches || window.deyttMapReducedMotion;
      const confirmedRoute = this.connectionTargetRoute || (isAuto ? this.autoExitRouteKey : this.route);
      const confirmedKey = confirmedRoute && (ROUTES[confirmedRoute]?.nodes || [confirmedRoute])
        .find(key => LOCATIONS[key] && this.isLocationAvailable(key));

      // 1. Gentle, minimalist connection ripple on successful connect
      if (!reduce && phase === "CONNECTED" && this.connectionBurstAt && (time - this.connectionBurstAt < 800)) {
        const burstT = (time - this.connectionBurstAt) / 800;
        const burstLoc = confirmedKey ? LOCATIONS[confirmedKey] : null;
        if (burstLoc) {
          const pt = this.projectLocation(burstLoc, 1.010);
          if (pt.z > 0.015) {
            context.save();
            const ringR = 5 + burstT * 22;
            const ringAlpha = (1 - burstT) * 0.6;
            context.beginPath();
            context.arc(pt.x, pt.y, ringR, 0, TAU);
            context.strokeStyle = androidPalette ? colors.routeHot : "rgba(0, 245, 180, " + ringAlpha.toFixed(2) + ")";
            if (androidPalette) context.globalAlpha = ringAlpha;
            context.lineWidth = Math.max(1, (1 - burstT) * 1.8);
            context.stroke();
            context.restore();
          }
        }
      }

      if (phase !== "STARTING" && phase !== "CHECKING") return;

      context.save();

      const drawPreviewArc = (fromKey, toKey, strokeColor, alpha) => {
        const points = [];
        for (let i = 0; i <= 80; i++) points.push(this.projectLanePoint(fromKey, toKey, i / 80, 0));
        context.beginPath();
        points.forEach((p, i) => {
          if (p.z <= -.02) return;
          if (!i || points[i - 1].z <= -.02) context.moveTo(p.x, p.y);
          else context.lineTo(p.x, p.y);
        });
        context.strokeStyle = strokeColor;
        context.globalAlpha = alpha;
        context.lineWidth = androidPalette ? 1.8 : 1.25;
        context.stroke();
        for (let i = 1; i < points.length; i++) {
          const a = points[i - 1], b = points[i];
          if (a.z <= -.02 || b.z <= -.02) continue;
          this.routeSegments.push({ ax: a.x, ay: a.y, bx: b.x, by: b.y,
            left: Math.min(a.x, b.x), top: Math.min(a.y, b.y),
            right: Math.max(a.x, b.x), bottom: Math.max(a.y, b.y) });
        }
      };

      const drawHopPulses = (links, color, pulseDuration) => {
        if (!links.length || reduce) return;
        for (let packet = 0; packet < 2; packet++) {
          const position = ((elapsed / (pulseDuration * links.length) + packet * 0.5) % 1) * links.length;
          // Trail strictly along the exact same traffic arc curve.
          for (let step = 8; step >= 1; step--) {
            const sample = position - 0.14 * step / 8;
            if (sample < 0) continue;
            const sIdx = Math.min(links.length - 1, Math.floor(sample));
            const [sFrom, sTo] = links[sIdx];
            const sPt = this.projectLanePoint(sFrom, sTo, sample - sIdx, 0);
            if (sPt.z <= -0.02) continue;
            const intensity = 1 - step / 9;
            context.beginPath();
            context.arc(sPt.x, sPt.y, 1.1 + intensity * 1.1, 0, TAU);
            context.fillStyle = color;
            context.globalAlpha = intensity * 0.45;
            context.fill();
          }
          const linkIndex = Math.min(links.length - 1, Math.floor(position));
          const [fromKey, toKey] = links[linkIndex];
          const pt = this.projectLanePoint(fromKey, toKey, position - linkIndex, 0);
          if (pt.z > -0.02) {
            context.beginPath();
            context.arc(pt.x, pt.y, 2.6, 0, TAU);
            context.fillStyle = androidPalette ? colors.node : "#FFFFFF";
            context.globalAlpha = 0.95;
            context.shadowColor = color;
            context.shadowBlur = 4;
            context.fill();
            context.shadowBlur = 0;
          }
        }
      };

      if (isAuto) {
        const candidateKeys = confirmedKey ? [confirmedKey] : LOCATION_ORDER.filter(key => key !== "moscow" && this.availableLocationKeys.has(key));
        candidateKeys.forEach((key, index) => {
          const point = this.projectLocation(LOCATIONS[key], 1.010);
          if (point.z <= .015) return;
          const phaseOffset = index * .19;
          const progress = reduce ? .35 : ((elapsed / 1050 + phaseOffset) % 1);
          const opacity = reduce ? .48 : Math.sin(Math.PI * progress) * .48;
          const accent = androidPalette ? colors.node : confirmedKey ? "#7CEAC0" : countryAccents[key];
          if (userLoc) {
            drawPreviewArc("user", key, accent, confirmedKey ? 0.34 : 0.16);
          }
          context.beginPath();
          context.arc(point.x, point.y, 6 + progress * 10, 0, TAU);
          context.globalAlpha = opacity;
          context.strokeStyle = accent;
          context.lineWidth = confirmedKey ? 1.25 : .85;
          context.stroke();

          if (userLoc && !reduce && !androidPalette) {
            const samplePosition = this.projectLanePoint("user", key, progress, 0);
            if (samplePosition.z > -.02) {
              context.beginPath();
              context.arc(samplePosition.x, samplePosition.y, confirmedKey ? 2.5 : 1.9, 0, TAU);
              context.fillStyle = accent;
              context.globalAlpha = 0.95;
              context.fill();
            }
          }
        });
      } else {
        const targetKey = confirmedKey || this.activeRouteNodeKeys()[0] || this.route;
        const targetLoc = LOCATIONS[targetKey];
        const accent = androidPalette ? (phase === "CHECKING" ? colors.upload : colors.routeHot) : phase === "CHECKING" ? "#00F5A0" : "#00D4FF";

        // Soft, calm breathing glow at the target node
        if (targetLoc) {
          const pt = this.projectLocation(targetLoc, 1.010);
          if (pt.z > 0.015) {
            const breathe = reduce ? .4 : .5 + .5 * Math.sin(elapsed * .004);
            context.beginPath();
            context.arc(pt.x, pt.y, 5 + breathe * 5, 0, TAU);
            context.strokeStyle = accent;
            context.globalAlpha = 0.3 + breathe * 0.35;
            context.lineWidth = 1.3;
            context.stroke();
          }
        }

        // Strict hop-by-hop pulses riding directly along the route's traffic arc lines
        const chainLinks = this.routeLinks();
        const links = chainLinks.length ? chainLinks : (userLoc && targetLoc ? [["user", targetKey]] : []);
        links.forEach(([fromKey, toKey]) => drawPreviewArc(fromKey, toKey, accent, 0.32));
        if (!androidPalette) drawHopPulses(links, accent, phase === "CHECKING" ? 750 : 900);
      }

      context.restore();
    }

    focusRoute() {
      const focusNodes = this.variant === "observatory"
        ? LOCATION_ORDER
        : this.route === "auto" && this.activeRouteNodeKeys().length
          ? this.activeRouteNodeKeys()
          : ROUTES[this.route].nodes;
      const routeNodes = focusNodes
        .filter((key) => this.isLocationAvailable(key));
      const locations = routeNodes.map((key) => LOCATIONS[key]);
      if (this.userLocation) locations.push(this.userLocation);
      if (!locations.length) return;
      const originKey = this.userLocation
        ? Math.round(this.userLocation.lat * 5) / 5 + ":" + Math.round(this.userLocation.lon * 5) / 5
        : "none";
      const focusSignature = this.variant + "|" + routeNodes.join(",") + "|" + originKey;
      if (focusSignature === this.lastFocusSignature) return;
      this.lastFocusSignature = focusSignature;
      const vectors = locations.map((location) => vector(location.lat, location.lon));
      const center = normalize(vectors.reduce(function (total, point) {
        return { x: total.x + point.x, y: total.y + point.y, z: total.z + point.z };
      }, { x: 0, y: 0, z: 0 }));
      const maxAngle = Math.max.apply(Math, vectors.map((point) => Math.acos(clamp(dot(point, center), -1, 1))));
      const target = locationFromVector(center);
      this.targetLat = clamp(target.lat, -62, 72);
      this.targetLon = nearestLongitude(this.centerLon, target.lon);
      if (this.overviewMode) {
        this.targetZoom = this.clampZoom(this.targetZoom);
        this.staticDirty = true;
        return;
      }
      // Desktop opens on the selected segment; wheel zoom reveals the whole globe.
      // Other clients retain the established Android/site framing.
      if (Number.isFinite(this.options.routeFocusMinZoom)) {
        const singleNode = routeNodes.length === 1 && !this.userLocation;
        const fitRadius = Math.min(this.width, this.height) * (this.options.routeFocusFill || .39);
        const fitZoom = fitRadius / Math.max(this.radius * Math.sin(maxAngle), this.radius * .055);
        const minZoom = this.options.routeFocusMinZoom;
        const maxZoom = this.options.routeFocusMaxZoom || minZoom;
        this.targetZoom = singleNode
          ? clamp(this.options.routeFocusSingleZoom || maxZoom, minZoom, maxZoom)
          : clamp(fitZoom * (this.options.routeFocusScale || 1), minZoom, maxZoom);
      } else {
        this.targetZoom = clamp(2.0 / Math.max(Math.sin(maxAngle), .2), 2.15, 2.85);
      }
      this.staticDirty = true;
    }

    focusMeasurement(key) {
      const location = LOCATIONS[key];
      if (!location) return;
      const locations = this.userLocation ? [this.userLocation, location] : [location];
      const vectors = locations.map((item) => vector(item.lat, item.lon));
      const center = normalize(vectors.reduce(function (total, point) {
        return { x: total.x + point.x, y: total.y + point.y, z: total.z + point.z };
      }, { x: 0, y: 0, z: 0 }));
      const maxAngle = Math.max.apply(Math, vectors.map((point) => Math.acos(clamp(dot(point, center), -1, 1))));
      const target = locationFromVector(center);
      this.targetLat = clamp(target.lat, -62, 72);
      this.targetLon = nearestLongitude(this.centerLon, target.lon);
      // A measurement is a close-up of one segment, not the whole network.
      // Fit the two endpoints first, then use the full close-up range for nearby points.
      const availableRadius = Math.min(this.width, this.height) * .47;
      const fitZoom = availableRadius / Math.max(this.radius * Math.sin(maxAngle), this.radius * .0125);
      this.targetZoom = clamp(Math.min(MAX_ZOOM, fitZoom), 1.28, MAX_ZOOM);
      this.staticDirty = true;
      this.start();
    }
  }

  async function create(root, options) {
    const atlas = new NetworkAtlas(root, options);
    root.querySelectorAll("[data-atlas-route]").forEach(function (button) {
      button.addEventListener("click", function () { atlas.setRoute(button.dataset.atlasRoute); });
    });
    try {
      return await atlas.init();
    } catch (error) {
      root.classList.add("has-error");
      const status = root.querySelector("[data-atlas-status]");
      if (status) status.textContent = "карта временно недоступна";
      throw error;
    }
  }

  window.DeyttAtlas = { create: create, routes: ROUTES, locations: LOCATIONS };
}());
