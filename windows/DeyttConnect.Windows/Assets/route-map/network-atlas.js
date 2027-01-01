(function () {
  "use strict";

  const DEG = Math.PI / 180;
  const TAU = Math.PI * 2;
  const MAX_ZOOM = 32;
  const ZOOM_EASE_MS = 115;
  const PAN_EASE_MS = 120;
  const LOCATION_ORDER = ["moscow", "spb"];
  const LABEL_OFFSETS = {
    nl: { x: -28, y: -26, align: "right" },
    de: { x: -28, y: 30, align: "right" },
    fi: { x: -24, y: -42, align: "right" },
    it: { x: 26, y: 32, align: "left" },
    ru: { x: 26, y: -38, align: "left" },
    spb: { x: 18, y: -32, align: "left" },
    user: { x: 26, y: -54, align: "left" }
  };
  const COMPACT_LABEL_OFFSETS = {
    nl: { x: -24, y: -26, align: "right" },
    de: { x: -24, y: 30, align: "right" },
    fi: { x: -20, y: -44, align: "right" },
    it: { x: 22, y: 32, align: "left" },
    ru: { x: 22, y: -38, align: "left" },
    spb: { x: 18, y: -32, align: "left" },
    user: { x: 22, y: -54, align: "left" }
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
      eyebrow: "европейские выходы",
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
    },
    "local:zapret": {
      title: "запрет",
      eyebrow: "локальный обход",
      nodes: [], links: [],
      steps: [["вы", "устройство"], ["запрет", "локальный фильтр dpi"], ["web", "прямой интернет"]],
      description: "трафик остаётся с вашим обычным ip и модифицируется локально на устройстве без удалённого vpn-сервера."
    }
  };
  const EN_COPY = {
    "\u0441\u0448\u0430": "USA",
    "польша": "Poland",
    "варшава": "Warsaw",
    "канада": "Canada",
    "запрет": "zapret",
    "локальный обход": "local bypass",
    "локальный фильтр dpi": "local dpi filter",
    "прямой интернет": "direct internet",
    "иркутск": "Irkutsk",
    "irkutsk": "Irkutsk",
    "москва": "Moscow",
    "уфа": "Ufa",
    "амстердам": "Amsterdam",
    "нидерланды": "Netherlands",
    "франкфурт": "Frankfurt",
    "франкфурт-на-майне": "Frankfurt am Main",
    "германия": "Germany",
    "хельсинки": "Helsinki",
    "финляндия": "Finland",
    "милан": "Milan",
    "италия": "Italy",
    "варшава": "Warsaw",
    "польша": "Poland",
    "торонто": "Toronto",
    "канада": "Canada",
    "нью-йорк": "New York",
    "сша": "USA",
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
      description: "Auto-select chooses an available European exit in Amsterdam, Frankfurt, Helsinki, or Italy based on network conditions."
    },
    "ru-de": {
      title: "Russia + Germany",
      eyebrow: "double route",
      steps: [["you", "device"], ["ru", "entry · Moscow"], ["de", "exit · Frankfurt"], ["web", "internet"]],
      description: "Traffic first enters through Moscow, then travels inside the network to Frankfurt and exits in Germany."
    },
    "local:zapret": {
      title: "Zapret",
      eyebrow: "local dpi bypass",
      steps: [["you", "device"], ["zapret", "local dpi filter"], ["web", "direct internet"]],
      description: "Traffic stays on your regular IP and is modified locally on the device to bypass DPI without a remote tunnel."
    }
  };

  function clamp(value, min, max) { return Math.max(min, Math.min(max, value)); }
  function mix(a, b, amount) { return a + (b - a) * amount; }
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
  function locationFromVector(point) {
    return { lat: Math.asin(clamp(point.y, -1, 1)) / DEG, lon: Math.atan2(point.z, point.x) / DEG };
  }
  function nearestLongitude(from, target) {
    return from + ((((target - from) + 540) % 360) - 180);
  }

  // A vertex average can fall in a bay or lake. Keep a valid center, otherwise
  // use the midpoint of the widest interior span near the same latitude.
  function inlandCenter(polygon, center) {
    const outer = polygon.rings[0];
    const lon = nearestLongitude(outer[0][0], center.lon);
    let south = 90, north = -90;
    for (const [, y] of outer) { south = Math.min(south, y); north = Math.max(north, y); }
    for (const lat of [center.lat, (south + north) / 2]) {
      const crossings = [];
      for (const ring of polygon.rings) {
        for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
          const [x0, y0] = ring[j], [x1, y1] = ring[i];
          if ((y0 > lat) !== (y1 > lat))
            crossings.push(x0 + (lat - y0) * (x1 - x0) / (y1 - y0));
        }
      }
      crossings.sort((a, b) => a - b);
      let widest = 0, midpoint = 0;
      for (let i = 1; i < crossings.length; i += 2) {
        const left = crossings[i - 1], right = crossings[i];
        if (lat === center.lat && left < lon && lon < right) return center;
        if (right - left > widest) { widest = right - left; midpoint = (left + right) / 2; }
      }
      if (widest > 0) return { lat, lon: nearestLongitude(0, midpoint) };
    }
    return center;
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
      const polygon = country.polygons.reduce((largest, item) =>
        item.rings[0].length > largest.rings[0].length ? item : largest);
      const ring = polygon.rings[0];
      if (!ring.length) continue;
      const center = locationFromVector(normalize(ring.reduce((total, point) => {
        const v = vector(point[1], point[0]);
        return { x: total.x + v.x, y: total.y + v.y, z: total.z + v.z };
      }, { x: 0, y: 0, z: 0 })));
      const SERVER_CITIES = {
        de: ["франкфурт", "германия", 50.1109, 8.6821],
        nl: ["амстердам", "нидерланды", 52.3676, 4.9041],
        fi: ["хельсинки", "финляндия", 60.1699, 24.9384],
        it: ["милан", "италия", 45.4642, 9.1900],
        ru: ["санкт-петербург", "россия", 59.9343, 30.3351],
        pl: ["варшава", "польша", 52.2297, 21.0122],
        ca: ["торонто", "канада", 43.6532, -79.3832],
        us: ["нью-йорк", "сша", 40.7128, -74.0060]
      };
      const serverMeta = SERVER_CITIES[code];
      const name = serverMeta ? serverMeta[1] : country.name || code.toUpperCase();
      const city = serverMeta ? serverMeta[0] : name;
      const coords = serverMeta
        ? { lat: serverMeta[2], lon: serverMeta[3] }
        : (code === "ca" ? { lat: 56.1304, lon: -106.3468 } : inlandCenter(polygon, center));
      LOCATIONS[code] = { code, city, country: name, countryId: country.id, ...coords };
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
    return {
      boundaryLines: decoded.map(boundaryLine),
      targetBoundaryLines: targetBoundaryLines,
      landPolygons: countries.flatMap(function (country) {
        return country.polygons.map(function (polygon) { return { rings: polygon.vectors }; });
      })
    };
  }

  class NetworkAtlas {
    constructor(root, options) {
      this.root = root;
      this.canvas = root.querySelector("canvas[data-atlas-interactive]") || root.querySelector("canvas");
      this.context = this.canvas.getContext("2d");
      this.tooltip = root.querySelector("[data-atlas-tooltip]");
      this.options = options || {};
      this.wheelZoomOnly = Boolean(this.options.wheelZoomOnly);
      this.variant = this.options.variant || "home";
      this.selectOnTap = this.options.selectOnTap !== false;
      this.root.dataset.atlasVariant = this.variant;
      this.route = "auto";
      this.language = "ru";
      this.userLocation = null;
      this.autoExitCountry = null;
      this.autoExitRouteKey = null;
      this.labelPlacements = new Map();
      this.routeInitialized = false;
      this.lastFocusSignature = null;
      this.routeHops = [];
      this.availableLocationKeys = new Set(LOCATION_ORDER.filter(key => key !== "moscow" && key !== "spb"));
      this.showcaseFocused = false;
      this.hovered = null;
      this.hoveredTrafficStream = null;
      this.inspectingStream = null;
      this.annotationFilter = null;
      this.dragging = false;
      this.activePointers = new Map();
      this.pinchDistance = 0;
      this.centerLon = Number.isFinite(this.options.initialLon) ? this.options.initialLon : 15;
      this.centerLat = Number.isFinite(this.options.initialLat) ? this.options.initialLat : 50;
      this.targetLon = this.centerLon;
      this.targetLat = this.centerLat;
      this.zoom = this.options.initialZoom || 1.1;
      this.targetZoom = this.zoom;
      this.lastPointer = { x: 0, y: 0 };
      this.velocityLon = 0;
      this.width = 0;
      this.height = 0;
      this.radius = 0;
      this.lastFrame = 0;
      this.frame = 0;
      this.visible = true;
      this.hostActive = true;
      this.reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");
      this.boundaryLines = [];
      this.targetBoundaryLines = [];
      this.landPolygons = [];
      this.pixelRatio = 1;
      this.preferredPixelRatio = 1;
      this.interactionQuality = false;
      this.staticCanvas = document.createElement("canvas");
      this.staticContext = this.staticCanvas.getContext("2d");
      this.overlayCanvas = document.createElement("canvas");
      this.overlayContext = this.overlayCanvas.getContext("2d");
      [this.staticCanvas, this.overlayCanvas].forEach((layer) => {
        layer.className = "network-atlas__cached-layer";
        layer.setAttribute("aria-hidden", "true");
        this.canvas.parentElement.insertBefore(layer, this.canvas);
      });
      this.packetSprites = new Map();
      this.labelContainer = this.root.querySelector("[data-atlas-annotations]");
      if (!this.labelContainer && this.canvas && this.canvas.parentElement) {
        this.labelContainer = document.createElement("div");
        this.labelContainer.className = "atlas-html-annotations";
        this.labelContainer.setAttribute("data-atlas-annotations", "");
        this.labelContainer.setAttribute("aria-hidden", "true");
        this.canvas.parentElement.appendChild(this.labelContainer);
      }
      this.domLabels = new Map();
      this.activeLabelsThisFrame = new Set();
      this.staticDirty = true;
      this.overlayDirty = true;
      this.renderCount = 0;
      this.staticRenderCount = 0;
      this.cameraMoving = false;
      this.trafficActive = false;
      this.trafficStartedAt = 0;
      this.projectedNodes = {};
      this.packetHits = [];
      this.routeHitSegments = [];
      this.trafficPausedAt = null;
      this.lastTrafficSelection = null;
      this.dragDistance = 0;
      this.pendingDragDx = 0;
      this.pendingDragDy = 0;
      this.pointerHistory = [];
      this.occupiedObstacles = null;
      this.projectedRingScratch = [];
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
      this.targetBoundaryLines = geography.targetBoundaryLines;
      this.landPolygons = geography.landPolygons;
      this.root.dataset.atlasStatus = "ready";
      this.root.classList.add("is-ready");
      this.resize();
      this.setRoute(this.options.route || "auto", false);
      this.start();
      this.root.dispatchEvent(new CustomEvent("deytt:atlas-ready", { detail: { atlas: this } }));
      return this;
    }

    bind() {
      this.canvas.addEventListener("pointerdown", (event) => {
        if (event.button !== 0) return;
        this.canvas.focus({ preventScroll: true });
        this.canvasRect = this.canvas.getBoundingClientRect();
        this.setInteractionQuality(true);
        this.canvas.style.cursor = "grabbing";
        if (this.tooltip) this.tooltip.hidden = true;
        this.activePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
        this.dragging = true;
        this.dragDistance = 0;
        this.velocityLon = 0;
        this.velocityLat = 0;
        const now = performance.now();
        this.lastMoveTime = now;
        this.pointerHistory = [{ time: now, x: event.clientX, y: event.clientY }];
        this.targetLon = this.centerLon;
        this.targetLat = this.centerLat;
        this.lastFrame = 0;
        this.lastPointer = { x: event.clientX, y: event.clientY, time: now };
        this.canvas.setPointerCapture(event.pointerId);
        this.root.classList.add("is-dragging");
        if (this.activePointers.size === 2) {
          const points = Array.from(this.activePointers.values());
          this.pinchDistance = Math.hypot(points[1].x - points[0].x, points[1].y - points[0].y);
        }
        this.start();
      });
      this.canvas.addEventListener("pointermove", (event) => {
        if (this.activePointers.has(event.pointerId)) this.activePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
        if (this.activePointers.size >= 2) {
          const points = Array.from(this.activePointers.values()).slice(0, 2);
          const distance = Math.hypot(points[1].x - points[0].x, points[1].y - points[0].y);
          if (!this.wheelZoomOnly && this.pinchDistance > 0 && distance > 0) {
            this.targetZoom = clamp(this.targetZoom * distance / this.pinchDistance, .82, MAX_ZOOM);
            this.markMapDirty();
          }
          this.pinchDistance = distance;
          this.start();
          return;
        }
        if (this.dragging) {
          const now = performance.now();
          const dx = event.clientX - this.lastPointer.x;
          const dy = event.clientY - this.lastPointer.y;
          this.lastPointer = { x: event.clientX, y: event.clientY, time: now };
          this.dragDistance += Math.hypot(dx, dy);

          // 1:1 Instantaneous direct tracking with pointer (zero rubber-band lag)
          const dragScale = 1 / Math.max(1, this.targetZoom);
          this.centerLon -= dx * 0.22 * dragScale;
          this.centerLat = clamp(this.centerLat + dy * 0.16 * dragScale, -62, 72);
          this.targetLon = this.centerLon;
          this.targetLat = this.centerLat;

          this.pointerHistory.push({ time: now, x: event.clientX, y: event.clientY });
          while (this.pointerHistory.length > 2 && now - this.pointerHistory[0].time > 80) {
            this.pointerHistory.shift();
          }

          this.markMapDirty();
          this.start();
        } else if (event.pointerType !== "touch") {
          const box = this.canvasRect || (this.canvasRect = this.canvas.getBoundingClientRect());
          const pointer = { x: event.clientX - box.left, y: event.clientY - box.top };
          this.updateHover(pointer);
        }
        this.start();
      });
      this.canvas.addEventListener("wheel", (event) => {
        event.preventDefault();
        this.canvas.focus({ preventScroll: true });
        this.setInteractionQuality(true);
        const delta = event.deltaMode === 1 ? event.deltaY * 40
          : event.deltaMode === 2 ? event.deltaY * this.height : event.deltaY;
        const detents = clamp(delta / 120, -2, 2);
        this.targetZoom = clamp(this.targetZoom * Math.pow(1.18, -detents), .82, MAX_ZOOM);
        this.overlayDirty = true;
        this.start();
      }, { passive: false });
      const release = (event) => {
        if (!this.activePointers.has(event.pointerId)) return;
        this.activePointers.delete(event.pointerId);
        this.pinchDistance = 0;
        this.dragging = this.activePointers.size > 0;
        const remaining = this.activePointers.values().next().value;
        if (remaining) {
          this.lastPointer = remaining;
        } else {
          this.root.classList.remove("is-dragging");
          this.canvas.style.cursor = "grab";
          if (event.type === "pointerup" && this.pointerHistory && this.pointerHistory.length >= 2) {
            const now = performance.now();
            const newest = this.pointerHistory[this.pointerHistory.length - 1];
            const timeSinceMove = now - newest.time;
            if (timeSinceMove < 70) {
              const oldest = this.pointerHistory[0];
              const dt = Math.max(12, newest.time - oldest.time);
              const dx = newest.x - oldest.x;
              const dy = newest.y - oldest.y;
              const dragScale = 1 / Math.max(1, this.targetZoom);
              const vx = -(dx / dt) * 16.667 * 0.22 * dragScale;
              const vy = (dy / dt) * 16.667 * 0.16 * dragScale;
              if (Math.abs(vx) > 0.02) this.velocityLon = clamp(vx, -5.0, 5.0);
              else this.velocityLon = 0;
              if (Math.abs(vy) > 0.02) this.velocityLat = clamp(vy, -3.0, 3.0);
              else this.velocityLat = 0;
            } else {
              this.velocityLon = 0;
              this.velocityLat = 0;
            }
          }
          this.pointerHistory = [];
        }
        if (event.pointerType === "touch") this.setHovered(null);
        if (event.type !== "pointerup") {
          this.velocityLon = 0;
          this.velocityLat = 0;
          this.dragDistance = 6;
        }
        this.start();
      };
      this.canvas.addEventListener("pointerup", release);
      this.canvas.addEventListener("pointercancel", release);
      this.canvas.addEventListener("lostpointercapture", release);
      this.canvas.addEventListener("pointerleave", () => {
        if (!this.dragging) {
          this.setHovered(null);
          this.setHoveredTrafficStream(null);
          this.canvas.style.cursor = "grab";
        }
      });
      this.canvas.addEventListener("click", (event) => {
        if (this.dragDistance > 5) return;
        const box = this.canvas.getBoundingClientRect();
        const pointer = { x: event.clientX - box.left, y: event.clientY - box.top };
        const line = this.findLineAt(pointer, 10);
        if (line) {
          this.lastTrafficSelection = line;
          this.lastTrafficPointer = { ...pointer, time: performance.now() };
          if (event.detail === 1) this.showTrafficHint();
          return;
        }
        if (this.tooltip) this.tooltip.hidden = true;
        // Clicking on the globe canvas should NOT select nodes or change routes/borders.
      });
      this.canvas.addEventListener("dblclick", (event) => {
        if (this.dragDistance > 5) return;
        const box = this.canvas.getBoundingClientRect();
        const pointer = { x: event.clientX - box.left, y: event.clientY - box.top };
        const recent = this.lastTrafficPointer && performance.now() - this.lastTrafficPointer.time < 700 && Math.hypot(pointer.x - this.lastTrafficPointer.x, pointer.y - this.lastTrafficPointer.y) < 25;
        const line = this.findLineAt(pointer, 12) || (recent ? this.lastTrafficSelection : null);
        if (!line?.isLine) return;
        event.preventDefault();
        clearTimeout(this.hintTimer);
        this.inspectingStream = line.stream.id;
        this.hoveredTrafficStream = line.stream.id;
        this.overlayDirty = true;
        this.showTrafficInspector(line);
        this.start();
      });
      this.canvas.addEventListener("keydown", (event) => {
        if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "+", "=", "-", "_", "0"].includes(event.key)) return;
        event.preventDefault();
        if (event.key === "ArrowLeft") this.targetLon -= 9;
        if (event.key === "ArrowRight") this.targetLon += 9;
        if (event.key === "ArrowUp") this.targetLat = clamp(this.targetLat + 7, -62, 72);
        if (event.key === "ArrowDown") this.targetLat = clamp(this.targetLat - 7, -62, 72);
        if (event.key === "+" || event.key === "=") this.targetZoom = clamp(this.targetZoom * 1.18, .82, MAX_ZOOM);
        if (event.key === "-" || event.key === "_") this.targetZoom = clamp(this.targetZoom / 1.18, .82, MAX_ZOOM);
        if (event.key === "0") {
          if (this.root.id === "stage-home" && window.deyttResetMapView) return window.deyttResetMapView();
          this.targetZoom = this.options.initialZoom || 1;
        }
        this.setInteractionQuality(true);
        this.markMapDirty();
        this.start();
      });
      const resizeObserver = new ResizeObserver(() => this.resize());
      resizeObserver.observe(this.canvas);
      window.addEventListener("resize", () => this.resize());
      new IntersectionObserver((entries) => {
        this.visible = entries[0].isIntersecting;
        if (this.visible) this.start();
      }, { rootMargin: "180px 0px" }).observe(this.canvas);
      new MutationObserver(() => {
        this.markMapDirty();
        this.start();
      }).observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
      this.reducedMotion.addEventListener("change", () => {
        this.markMapDirty();
        this.start();
      });
      document.addEventListener("visibilitychange", () => {
        if (document.hidden && this.frame) {
          cancelAnimationFrame(this.frame);
          this.frame = 0;
        } else if (!document.hidden) {
          this.lastFrame = 0;
          this.start();
        }
      });
    }

    updateOccupiedObstacles() {
      const rectangle = this.canvas.getBoundingClientRect();
      this.canvasRect = rectangle;
      const occupied = [];
      this.root.querySelectorAll(".home-panel-shell, .home-compact, [data-traffic-inspector]").forEach(control => {
        if (control.hidden || control.getAttribute("aria-hidden") === "true" || getComputedStyle(control).display === "none" || getComputedStyle(control).visibility === "hidden") return;
        const rect = control.getBoundingClientRect();
        if (rect.width && rect.height) {
          occupied.push({
            left: rect.left - rectangle.left - 10,
            top: rect.top - rectangle.top - 10,
            width: rect.width + 20,
            height: rect.height + 20
          });
        }
      });
      this.occupiedObstacles = occupied;
      return occupied;
    }

    resize() {
      const rectangle = this.canvas.getBoundingClientRect();
      this.canvasRect = rectangle;
      this.updateOccupiedObstacles();
      // Retained native pages briefly report a zero-sized surface when hidden.
      // Keep their geography bitmap instead of rebuilding a 1px globe and back.
      if (rectangle.width < 1 || rectangle.height < 1 || !this.hostActive) return;
      const previousWidth = this.width;
      const previousHeight = this.height;
      const pixelRatioCap = this.options.pixelRatioCap ||
        (rectangle.width < 520 || (navigator.connection && navigator.connection.saveData) ? 1.35 : 1.5);
      const pixelRatioFloor = Math.min(this.options.pixelRatioFloor || 1, pixelRatioCap);
      const preferredRatio = Math.min(Math.max(window.devicePixelRatio || 1, pixelRatioFloor), pixelRatioCap);
      const layoutMode = [this.root.classList.contains("is-immersive"), this.root.classList.contains("is-zoomed")].join(":");
      if (previousWidth === Math.round(rectangle.width) && previousHeight === Math.round(rectangle.height)
        && this.preferredPixelRatio === preferredRatio && this.layoutMode === layoutMode) return;
      this.layoutMode = layoutMode;
      this.preferredPixelRatio = preferredRatio;
      this.width = Math.max(1, Math.round(rectangle.width));
      this.height = Math.max(1, Math.round(rectangle.height));
      if (this.width !== previousWidth || this.height !== previousHeight) this.labelPlacements.clear();
      this.setCanvasResolution(this.interactionQuality
        ? this.options.stableGeography ? this.preferredPixelRatio : Math.min(this.preferredPixelRatio, this.options.interactionPixelRatio || .85)
        : this.preferredPixelRatio);
      // Keep the bitmap and sphere size stable while the panel docks. Only
      // the camera moves, so crossing the breakpoint never crops the left column.
      const tiled = this.root.id === "stage-home" && this.width >= 780 && this.width < 1180 &&
        !this.root.classList.contains("is-immersive");
      const globeWidth = tiled ? this.width * .955 - 350 : this.width;
      this.radius = this.root.classList.contains("is-immersive")
        ? Math.min(this.width, this.height) * 0.47
        : this.width < 1180
          ? Math.min(globeWidth, tiled ? this.height - 54 : this.height) * (this.root.id === "stage-home" ? .51 : .405)
          : Math.min(this.width * 0.33, this.height * 0.48);
      this.targetCenterX = this.width * (this.width >= 1180 && !this.root.classList.contains("is-zoomed") && !this.root.classList.contains("is-immersive") ? .34 : .5);
      if (tiled && !this.root.classList.contains("is-zoomed")) this.targetCenterX = globeWidth / 2;

      this.targetCenterY = this.height * (this.root.classList.contains("is-zoomed") || this.root.classList.contains("is-immersive") ? .62 : .5);
      if (tiled) this.targetCenterY = this.height / 2 + 27;
      if (!Number.isFinite(this.centerX) || previousWidth !== this.width || this.reducedMotion.matches || this.root.classList.contains("reduce-motion"))
        this.centerX = this.targetCenterX;
      if (!Number.isFinite(this.centerY) || previousHeight !== this.height || this.reducedMotion.matches || this.root.classList.contains("reduce-motion"))
        this.centerY = this.targetCenterY;
      this.markMapDirty();
      if (this.currentBasis) {
        // ResizeObserver runs after RAF and before paint. Replacing a canvas
        // bitmap here clears it; waiting for the next RAF exposes a blank
        // strip for one native resize frame. Paint the new geometry now.
        this.currentBasis = this.basis();
        const colors = this.colors();
        this.renderStatic(colors);
        this.placeStaticCanvas();
        this.renderOverlay(colors);
        this.context.clearRect(0, 0, this.width, this.height);
        if (this.trafficActive) this.drawTraffic(colors, performance.now());
      }
      this.start();
    }

    setCanvasResolution(ratio) {
      const detailRatio = this.preferredPixelRatio;
      const padding = this.options.stableGeography ? 128 : 0;
      const staticWidth = this.width + padding * 2, staticHeight = this.height + padding * 2;
      if (Math.abs(this.pixelRatio - ratio) < .01 && this.staticCanvas.width === Math.round(staticWidth * ratio)
        && this.staticCanvas.height === Math.round(staticHeight * ratio)
        && this.canvas.width === Math.round(this.width * detailRatio)
        && this.canvas.height === Math.round(this.height * detailRatio)) return;
      this.pixelRatio = ratio;
      const width = Math.round(this.width * detailRatio);
      const height = Math.round(this.height * detailRatio);
      this.canvas.width = width;
      this.canvas.height = height;
      this.context.setTransform(detailRatio, 0, 0, detailRatio, 0, 0);
      // Geographic pixels may be lighter during motion; labels and packets
      // retain their display resolution throughout the gesture.
      // A small overscan keeps center easing on the compositor rather than
      // repainting the entire geography for each newly exposed edge pixel.
      this.staticPadding = padding;
      this.staticCanvas.width = Math.round(staticWidth * ratio);
      this.staticCanvas.height = Math.round(staticHeight * ratio);
      Object.assign(this.staticCanvas.style, { left: -padding + "px", top: -padding + "px", right: "auto", bottom: "auto", width: staticWidth + "px", height: staticHeight + "px" });
      this.staticContext.setTransform(ratio, 0, 0, ratio, padding * ratio, padding * ratio);
      this.overlayCanvas.width = width;
      this.overlayCanvas.height = height;
      this.overlayContext.setTransform(detailRatio, 0, 0, detailRatio, 0, 0);
      this.markMapDirty();
    }

    setInteractionQuality(active) {
      this.interactionQuality = Boolean(active);
      // Stable canvas resolution: keep resolution rock-solid at preferredPixelRatio to prevent GPU buffer reallocation hitches.
    }

    markMapDirty() {
      this.staticDirty = true;
      this.overlayDirty = true;
    }

    basis() {
      const phi = this.centerLat * DEG;
      const lambda = this.centerLon * DEG;
      return {
        east: { x: -Math.sin(lambda), y: 0, z: Math.cos(lambda) },
        north: { x: -Math.sin(phi) * Math.cos(lambda), y: Math.cos(phi), z: -Math.sin(phi) * Math.sin(lambda) },
        forward: { x: Math.cos(phi) * Math.cos(lambda), y: Math.sin(phi), z: Math.cos(phi) * Math.sin(lambda) }
      };
    }

    projectVector(point, lift) {
      const basis = this.currentBasis;
      const scale = this.radius * this.zoom * (lift || 1);
      return {
        x: this.centerX + dot(point, basis.east) * scale,
        y: this.centerY - dot(point, basis.north) * scale,
        z: dot(point, basis.forward),
        lift: lift || 1
      };
    }

    projectLocation(location, lift) { return this.projectVector(vector(location.lat, location.lon), lift); }

    colors() {
      const windowsHome = document.documentElement.dataset.atlasProfile === "windows";
      const observatory = this.variant === "observatory";
      const appTheme = document.documentElement.dataset.appTheme;
      if (windowsHome && document.documentElement.hasAttribute("data-material")) {
        const dark = appTheme !== "light";
        const node = dark ? "#E4D5FF" : "#624695";
        const route = dark ? "#F1EBFF" : "#51426F";
        return {
          matte: true, routeFocus: true, grid: null, sphereLight: dark ? "#655B79" : "#E8D4F8",
          sphereMid: dark ? "#514862" : "#D1AFE9", sphereShade: dark ? "#393247" : "#C39FDD",
          rimLight: dark ? "#CFC2EF" : "#FFF3FF", sphereEdge: "transparent",
          atmosphere: "transparent", atmosphereSoft: "transparent",
          land: dark ? "#9584A7" : "#D7B9EF", landDim: dark ? "#807090" : "#CDAAE8",
          landHot: dark ? "#AA98C6" : "#F2DFFF", landHighlight: dark ? "#BFB2CE" : "#F1DFFF",
          landShadow: dark ? "#110A2066" : "#67398680",
          landWall: dark ? "#463B54" : "#AA82C9", landLip: dark ? "#C6BADC" : "#FFF1FF",
          limb: dark ? "#181425" : "#A164C7", landRelief: dark ? "#463B54" : "#AA82C9",
          landLow: dark ? "#6B5C7C" : "#BF96DD",
          border: dark ? "#423752" : "#AB85C8", borderAlpha: .32, borderWidth: .85,
          borderHot: node, borderGlow: "transparent", route, routeHot: node,
          material: true, upload: route, download: dark ? "#B5C4FF" : "#4358AC",
          control: dark ? "#D5A9F5" : "#873BAA", node, nodeCore: node,
          particle: "#FFFFFF", trafficGlow: dark, lineEdgeAlpha: dark ? 0 : .3,
          label: dark ? "#F4EEFC" : "#292139", labelMuted: dark ? "#CFC5DE" : "#5F5570",
          labelBg: dark ? "#272330" : "#FFFFFF", labelLeader: node, labelBorder: node,
          nodeHalo: dark ? "#B5A2E8" : "#9B82D0", nodeHoverHalo: dark ? "#B5A2E8" : "#9B82D0",
          nodeUserHalo: dark ? "#B5A2E8" : "#9B82D0"
        };
      }
      if (windowsHome && appTheme === "light") return {
        sphereLight: "#e3e3e3", sphereMid: "#c9c9c9", sphereShade: "#a8a8a8",
        sphereEdge: "rgba(50,50,50,.3)", grid: null,
        land: "#969696", landDim: "#757575", landHot: "#7a7a7a",
        landHighlight: "#a6a6a6", landRelief: "#828282", landLow: "#606060",
        border: "#242424", borderAlpha: .27, borderWidth: .65,
        borderHot: "#0d7665", borderGlow: "rgba(25,90,76,.22)", route: "#8e5703", routeHot: "#a86f00",
        download: "#8e5703", downloadHot: "#a86f00", upload: "#096952", uploadHot: "#168269",
        control: "#6141ad", controlHot: "#7453bb", node: "#f5f5f5", nodeCore: "#086a55",
        label: "#f5f5f5", labelMuted: "#b9b9b9", labelBg: "#222"
      };
      if (windowsHome && appTheme === "legacy") return {
        sphereLight: "#34465b", sphereMid: "#243345", sphereShade: "#111b29",
        sphereEdge: "rgba(141,161,185,.38)", grid: null,
        land: "#768ca4", landDim: "#607287", landHot: "#71869e",
        landHighlight: "#a4b8d0", landRelief: "#121d2b", landLow: "#506277",
        border: "#aab8c9", borderAlpha: .38, borderWidth: .8,
        borderHot: "#39e8bd", borderGlow: "rgba(57,232,189,.24)", route: "#ffbd32", routeHot: "#ffc857",
        download: "#ffbd32", downloadHot: "#ffe08a", upload: "#39e8bd", uploadHot: "#90f4da",
        control: "#b897ff", controlHot: "#d9c9ff", node: "#f2f5fc", nodeCore: "#39e8bd",
        label: "#e6ecf5", labelMuted: "#a3b0c2", labelBg: "#0f1723"
      };
      if (windowsHome) return {
        graphite: true,
        sphereLight: "#242424", sphereMid: "#131313", sphereShade: "#080808",
        sphereEdge: "rgba(128,128,128,.15)",
        grid: null, land: "#484848", landDim: "#313131", landHot: "#555555",
        landHighlight: "#626262", landRelief: "#080808", landLow: "#202020",
        border: "#9a9a9a", borderAlpha: .25, borderWidth: .65, borderHot: "#39E8BD", borderGlow: "rgba(57,232,189,.24)",
        route: "#FFBD32", routeHot: "#FFC857", download: "#FFBD32", downloadHot: "#FFE08A",
        upload: "#39E8BD", uploadHot: "#90F4DA", control: "#B897FF", controlHot: "#D9C9FF",
        node: "#F5F5F5", nodeCore: "#39E8BD", label: "#F5F5F5", labelMuted: "#A0A0A0",
        labelBg: "rgba(16,16,16,.96)", labelLeader: "#a0a0a0", labelBorder: "rgba(160,160,160,.26)"
      };
      if (observatory) return {
        sphereLight: "#101832", sphereMid: "#0a1122", sphereShade: "#060a15", sphereEdge: "rgba(129,226,255,.42)", atmosphere: "rgba(99,126,255,.20)", atmosphereSoft: "rgba(99,126,255,.1)", rimLight: "rgba(129,226,255,.4)",
        grid: null, land: "rgba(196,212,248,.28)", landDim: "rgba(150,166,212,.30)", landHot: "#7fe0ff",
        border: "rgba(186,203,248,.20)", borderHot: "#7fe0ff", borderGlow: "rgba(129,226,255,.78)", route: "#5d6eff", routeHot: "#7fe0ff",
        download: "#ff62b0", downloadHot: "#ffd166", upload: "#63dfb3", uploadHot: "#b8f6dc",
        node: "#f6fbff", nodeCore: "#63dfb3", label: "#f7f9ff", labelMuted: "#9daac4", labelBg: "rgba(8,13,27,.91)"
      };
      const dark = document.documentElement.dataset.theme === "dark";
      return dark ? {
        sphereLight: "#101827", sphereMid: "#0b121d", sphereShade: "#070c13", sphereEdge: "rgba(140,163,255,.38)", atmosphere: "rgba(0,0,0,0)", atmosphereSoft: "rgba(0,0,0,0)", rimLight: "rgba(0,0,0,0)",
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

      if (colors.atmosphere && colors.atmosphere !== "rgba(0,0,0,0)") {
        const haloScale = 1.38;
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
      }

      const gradient = context.createRadialGradient(x - radius * .36, y - radius * .42, radius * .03, x + radius * .12, y + radius * .16, radius * 1.14);
      gradient.addColorStop(0, colors.sphereLight);
      gradient.addColorStop(.55, colors.graphite ? colors.sphereMid : colors.sphereLight);
      gradient.addColorStop(.86, colors.sphereMid);
      gradient.addColorStop(1, colors.sphereShade);
      context.save();
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.clip();
      context.fillStyle = gradient;
      context.fill();
      /* Lit limb: two short bright arcs on the light side only — left-top
       * and right-bottom of the light source — instead of a full outline. */
      if (colors.rimLight && colors.rimLight !== "rgba(0,0,0,0)") {
        context.save();
        context.lineWidth = Math.max(1.5, radius * 0.012);
        context.lineCap = "round";
        context.strokeStyle = colors.rimLight;
        context.shadowColor = colors.rimLight;
        context.shadowBlur = 0;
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
      }
      context.restore();

      context.strokeStyle = colors.sphereEdge;
      context.lineWidth = 1.5;
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.stroke();
      if (colors.graphite) return;
      const gloss = context.createRadialGradient(x - radius * .42, y - radius * .48, 0, x - radius * .42, y - radius * .48, radius * .82);
      gloss.addColorStop(0, "rgba(255,255,255,.16)");
      gloss.addColorStop(.44, "rgba(255,255,255,.03)");
      gloss.addColorStop(1, "rgba(255,255,255,0)");
      context.fillStyle = gloss;
      context.beginPath();
      context.arc(x, y, radius, 0, TAU);
      context.fill();
    }

    drawBorders(colors) {
      const context = this.context;
      this.drawLand(colors);
      const horizon = 0.012;
      const basis = this.currentBasis;
      const east = basis.east;
      const north = basis.north;
      const fwd = basis.forward;
      const scale = this.radius * this.zoom * 1.001;
      const cx = this.centerX;
      const cy = this.centerY;
      const maxJump = this.radius * this.zoom * .24;
      const maxJumpSq = maxJump * maxJump;
      const pointStep = 1; // Always full-resolution borders during rotation and idle (no jumping/simplification)

      const horizonPoint = (from, to, zFrom, zTo) => {
        const denom = zTo - zFrom;
        const t = Math.abs(denom) > 1e-6 ? clamp((horizon - zFrom) / denom, 0, 1) : 0.5;
        const px = from.x + t * (to.x - from.x);
        const py = from.y + t * (to.y - from.y);
        const pz = from.z + t * (to.z - from.z);
        const len = Math.hypot(px, py, pz) || 1;
        const nx = px / len, ny = py / len, nz = pz / len;
        return {
          x: cx + (nx * east.x + ny * east.y + nz * east.z) * scale,
          y: cy - (nx * north.x + ny * north.y + nz * north.z) * scale
        };
      };

      const strokeLines = (lines, style, width, alpha) => {
        const len = lines.length;
        if (!len) return;
        context.save();
        context.lineCap = "round";
        context.lineJoin = "round";
        context.strokeStyle = style;
        context.lineWidth = width;
        context.globalAlpha = alpha;
        context.beginPath();

        for (let l = 0; l < len; l++) {
          const line = lines[l];
          const points = line.points || line;
          const pLen = points.length;
          let drawing = false;
          let prevX = 0, prevY = 0;
          let prevV = null, prevZ = 0;

          for (let i = 0; i < pLen; i += pointStep) {
            const ptIndex = (i >= pLen - pointStep && i !== pLen - 1) ? pLen - 1 : i;
            const v = points[ptIndex].vector;
            const z = v.x * fwd.x + v.y * fwd.y + v.z * fwd.z;
            if (z <= horizon) {
              if (drawing && prevV) {
                const edge = horizonPoint(prevV, v, prevZ, z);
                const dx = edge.x - prevX, dy = edge.y - prevY;
                if (dx * dx + dy * dy <= maxJumpSq) context.lineTo(edge.x, edge.y);
              }
              drawing = false;
              prevV = v;
              prevZ = z;
              continue;
            }
            const x = cx + (v.x * east.x + v.y * east.y + v.z * east.z) * scale;
            const y = cy - (v.x * north.x + v.y * north.y + v.z * north.z) * scale;
            if (drawing) {
              const dx = x - prevX, dy = y - prevY;
              if (dx * dx + dy * dy > maxJumpSq) {
                context.moveTo(x, y);
              } else {
                context.lineTo(x, y);
              }
            } else {
              if (prevV && prevZ <= horizon) {
                const edge = horizonPoint(prevV, v, prevZ, z);
                context.moveTo(edge.x, edge.y);
                const dx = x - edge.x, dy = y - edge.y;
                if (dx * dx + dy * dy <= maxJumpSq) context.lineTo(x, y);
              } else {
                context.moveTo(x, y);
              }
              drawing = true;
            }
            prevX = x;
            prevY = y;
            prevV = v;
            prevZ = z;
          }
        }
        context.stroke();
        context.restore();
      };
      const borderAlpha = colors.borderAlpha ?? (this.variant === "observatory" ? .38 : .28);
      const borderWidth = colors.borderWidth ?? (this.width < 520 ? .48 : .62);
      strokeLines(this.boundaryLines, colors.border, borderWidth, borderAlpha);
      if (this.variant !== "observatory") return;
      const filterKey = this.annotationFilter ? Array.from(this.annotationFilter).sort().join(",") : "";
      const currentCacheKey = `${this.route}|${filterKey}`;
      if (this._cachedActiveLinesKey !== currentCacheKey || !this._cachedActiveLines) {
        const route = ROUTES[this.route] || ROUTES.auto;
        const activeKeys = this.annotationFilter ? Array.from(this.annotationFilter) : route.nodes;
        const activeCountryIds = new Set(activeKeys.map((key) => LOCATIONS[key] && LOCATIONS[key].countryId).filter(Boolean));
        this._cachedActiveLines = this.targetBoundaryLines.filter((line) => activeCountryIds.has(line.countryId));
        this._cachedActiveLinesKey = currentCacheKey;
      }
      const activeLines = this._cachedActiveLines;
      strokeLines(activeLines, colors.borderGlow, this.width < 520 ? 2.6 : 3.4, .24);
      strokeLines(activeLines, colors.borderHot, this.width < 520 ? .82 : 1.05, .72);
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
          }
        }
        if (visibleCount === 0) return [];
        for (let i = 0; i < len; i++) {
          const pt = ring[i];
          scratch[i].x = cx + (pt.x * east.x + pt.y * east.y + pt.z * east.z) * scale;
          scratch[i].y = cy - (pt.x * north.x + pt.y * north.y + pt.z * north.z) * scale;
        }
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
        for (let index = 1; index < segment.length; index += 1)
          landPath.lineTo(segment[index].x, segment[index].y);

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
        const steps = Math.max(1, Math.ceil(Math.abs(arc) * globeRadius / 8));
        for (let step = 1; step <= steps; step += 1) {
          const angle = endAngle + arc * step / steps;
          landPath.lineTo(globeX + Math.cos(angle) * globeRadius, globeY + Math.sin(angle) * globeRadius);
        }
        landPath.closePath();
      };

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
      const traceLand = () => {
        this.landPolygons.forEach((polygon) => polygon.rings.forEach((ring) => {
          pathForRing(ring).forEach((segment) => traceClippedRing(segment, globeX, globeY));
        }));
      };
      traceLand();
      if (colors.routeFocus) {
        this.drawMaterialLand(landPath, colors, globeRadius);
        return;
      }
      context.save();
      const isLight = document.documentElement.dataset.theme === "light";
      const relief = (this.options.landDepth === false && !isLight) ? 0 : (isLight ? 1.5 : clamp(globeRadius * .014, 2, 5));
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
      context.shadowColor = "transparent";
      context.shadowBlur = 0;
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
      ctx.save();
      ctx.translate(depth * .45, depth);
      ctx.fillStyle = colors.landWall;
      ctx.shadowOffsetX = pixelDepth * .45;
      ctx.shadowOffsetY = pixelDepth * .8;
      ctx.shadowBlur = pixelDepth * 1.8;
      ctx.shadowColor = colors.landShadow;
      ctx.fill(path, "evenodd");
      ctx.restore();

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

    trafficStreams(colors) {
      const english = this.language === "en";
      const windowsHome = document.documentElement.dataset.atlasProfile === "windows";
      const dark = document.documentElement.dataset.theme !== "light";
      const contrast = windowsHome && !colors.material
        ? dark
          ? { upload: "#FF7798", uploadHot: "#FFE2EA", download: "#FFCE55", downloadHot: "#FFF4CB", control: "#AF8CFF", controlHot: "#EFE5FF" }
          : { upload: "#FF5278", uploadHot: "#FFCDDD", download: "#F6AD11", downloadHot: "#FFE9A6", control: "#824BFF", controlHot: "#D9C5FF" }
        : colors;
      return [
        { id: "upload", label: english ? "Outbound data" : "исходящие данные", direction: "forward", color: contrast.upload || contrast.routeHot, bright: colors.material ? colors.upload : contrast.uploadHot || contrast.routeHot, lane: colors.material ? -1 : .07, duration: 3400, phase: 0 },
        { id: "download", label: english ? "Return traffic" : "ответный трафик", direction: "reverse", color: contrast.download || contrast.route, bright: colors.material ? colors.download : contrast.downloadHot || contrast.routeHot, lane: colors.material ? 0 : .17, duration: 3000, phase: .34 },
        { id: "control", label: english ? "Service traffic" : "служебный трафик", direction: "forward", color: contrast.control || (dark ? "#D58CFF" : "#E052C0"), bright: colors.material ? colors.control : contrast.controlHot || contrast.routeHot, lane: colors.material ? 1 : .27, duration: 3800, phase: .68 }
      ];
    }

    projectLanePoint(fromKey, toKey, amount, laneOffset) {
      const fromLocation = fromKey === "user" ? this.userLocation : LOCATIONS[fromKey];
      const toLocation = toKey === "user" ? this.userLocation : LOCATIONS[toKey];
      if (!fromLocation || !toLocation) return { x: 0, y: 0, z: -1 };
      const from = vector(fromLocation.lat, fromLocation.lon);
      const to = vector(toLocation.lat, toLocation.lon);
      const start = this.projectVector(from, 1.008);
      const end = this.projectVector(to, 1.008);
      const point = this.projectVector(slerp(from, to, amount), 1.008);
      const distance = Math.hypot(end.x - start.x, end.y - start.y);
      // Android uses integer lanes (-1, 0, 1). Classic uses fractional offsets.
      if (Number.isInteger(laneOffset)) {
        const dx = end.x - start.x, dy = end.y - start.y;
        const normal = (Math.sign(dx) || Math.sign(dy)) / Math.max(distance, .001);
        const height = Math.min(distance * .25, 30) - laneOffset * Math.min(distance * .205, 8);
        const bow = 4 * amount * (1 - amount) * height * normal;
        return { x: point.x + dy * bow, y: point.y - dx * bow, z: point.z };
      }
      // A shared geographic anchor at either end, with three visibly different
      // bows above the surface. Reversing a flow never changes its lane.
      return { x: point.x, y: point.y - Math.sin(amount * Math.PI) * distance * laneOffset, z: point.z };
    }

    drawArc(fromKey, toKey, stream) {
      const context = this.context;
      const points = [];
      const segments = 80;
      for (let index = 0; index <= segments; index += 1)
        points.push(this.projectLanePoint(fromKey, toKey, index / segments, stream.lane));
      context.save();
      context.beginPath();
      let drawing = false;
      points.forEach((point) => {
        if (point.z <= -.02) { drawing = false; return; }
        if (!drawing) context.moveTo(point.x, point.y);
        else context.lineTo(point.x, point.y);
        drawing = true;
      });
      context.lineCap = "round";
      context.lineJoin = "round";
      const emphasized = this.hoveredTrafficStream === stream.id || this.inspectingStream === stream.id;
      const dark = document.documentElement.dataset.theme !== "light";
      // A faint colored halo and a continuous satin core keep the three
      // lanes vivid. No offset outline that makes them look like wires.
      context.strokeStyle = stream.color;
      context.globalAlpha = emphasized ? .24 : dark ? .18 : .13;
      context.lineWidth = emphasized ? 7 : 5.8;
      context.shadowBlur = 0;
      context.stroke();
      const sheen = context.createLinearGradient(points[0].x, points[0].y, points[segments].x, points[segments].y);
      sheen.addColorStop(0, stream.color);
      sheen.addColorStop(.22, stream.color);
      sheen.addColorStop(.5, stream.bright);
      sheen.addColorStop(.78, stream.color);
      sheen.addColorStop(1, stream.color);
      context.strokeStyle = sheen;
      context.globalAlpha = 1;
      context.lineWidth = emphasized ? 3.1 : 2.3;
      context.stroke();
      if (emphasized) {
        context.globalAlpha = .9;
        context.strokeStyle = "#FFFFFF";
        context.lineWidth = .75;
        context.shadowBlur = 0;
        context.stroke();
      }
      context.globalAlpha = 1;
      context.shadowBlur = 0;
      context.restore();
      for (let index = 1; index < points.length; index += 1) {
        if (points[index - 1].z > .015 && points[index].z > .015)
          this.routeHitSegments.push({ a: points[index - 1], b: points[index], stream, fromKey, toKey });
      }
    }

    isLocalBypass() {
      return this.route === "local:zapret" || (this.trafficActive && this.autoExitRouteKey === "local:zapret");
    }

    drawRoutes(colors) {
      this.routeHitSegments = [];
      if (this.isLocalBypass()) {
        this.drawLocalBypassShield(colors);
        return;
      }
      const links = this.routeLinks();
      if (!links.length) return;
      const streams = this.trafficStreams(colors).filter((stream) =>
        this.inspectingStream == null || stream.id === this.inspectingStream);
      links.forEach((link) => streams.forEach((stream) => this.drawArc(link[0], link[1], stream)));
    }

    drawLocalBypassShield(colors) {
      const point = this.userLocation
        ? this.projectLocation(this.userLocation, 1.008)
        : { x: this.centerX, y: this.centerY, z: 1 };
      if (!point || point.z <= 0.015) return;
      const context = this.context;
      const active = this.trafficActive;
      const baseColor = active ? "#34D399" : "#38BDF8";
      context.save();
      context.beginPath();
      context.arc(point.x, point.y, 17, 0, TAU);
      context.strokeStyle = baseColor;
      context.globalAlpha = active ? 0.55 : 0.34;
      context.lineWidth = 1.6;
      context.stroke();

      context.setLineDash([4, 4]);
      context.beginPath();
      context.arc(point.x, point.y, 29, 0, TAU);
      context.strokeStyle = baseColor;
      context.globalAlpha = active ? 0.42 : 0.22;
      context.lineWidth = 1.2;
      context.stroke();
      context.setLineDash([]);

      const streams = this.trafficStreams(colors);
      const angles = [-0.65, 0.35, 2.35];
      streams.forEach((stream, index) => {
        const angle = angles[index % angles.length];
        const endX = point.x + Math.cos(angle) * 44;
        const endY = point.y + Math.sin(angle) * 44;
        const ctrlX = point.x + Math.cos(angle - 0.35) * 28;
        const ctrlY = point.y + Math.sin(angle - 0.35) * 28;
        context.beginPath();
        context.moveTo(point.x, point.y);
        context.quadraticCurveTo(ctrlX, ctrlY, endX, endY);
        context.strokeStyle = stream.color;
        context.globalAlpha = active ? 0.55 : 0.25;
        context.lineWidth = 1.5;
        context.stroke();
      });
      context.restore();
    }

    drawTraffic(colors, time) {
      this.packetHits = [];
      const streams = this.trafficStreams(colors).filter((stream) =>
        this.inspectingStream == null || stream.id === this.inspectingStream);

      if (this.isLocalBypass()) {
        const point = this.userLocation
          ? this.projectLocation(this.userLocation, 1.008)
          : { x: this.centerX, y: this.centerY, z: 1 };
        if (!point || point.z <= 0.015) return;
        const context = this.context;
        const elapsed = Math.max(0, time - this.trafficStartedAt);
        if (!this.reducedMotion.matches) {
          const wave = (elapsed / 2200) % 1;
          context.save();
          context.globalAlpha = (1 - wave) * 0.45;
          context.beginPath();
          context.arc(point.x, point.y, 12 + wave * 34, 0, TAU);
          context.strokeStyle = "#34D399";
          context.lineWidth = 2;
          context.stroke();
          context.restore();
        }
        const angles = [-0.65, 0.35, 2.35];
        streams.forEach((stream, streamIndex) => {
          const angle = angles[streamIndex % angles.length];
          const endX = point.x + Math.cos(angle) * 44;
          const endY = point.y + Math.sin(angle) * 44;
          const ctrlX = point.x + Math.cos(angle - 0.35) * 28;
          const ctrlY = point.y + Math.sin(angle - 0.35) * 28;
          const phase = this.reducedMotion.matches ? 0.6 : ((elapsed / (stream.duration * 0.72) + stream.phase) % 1);
          const count = this.reducedMotion.matches ? 1 : 2;
          for (let packet = 0; packet < count; packet += 1) {
            const p = (phase + packet * 0.5) % 1;
            const amount = stream.direction === "reverse" ? 1 - p : p;
            const inv = 1 - amount;
            const x = inv * inv * point.x + 2 * inv * amount * ctrlX + amount * amount * endX;
            const y = inv * inv * point.y + 2 * inv * amount * ctrlY + amount * amount * endY;
            this.drawPacketDot(x, y, stream, packet === 0, 0.92);
            this.packetHits.push({ x, y, stream, fromKey: "user", toKey: "user", sequence: packet + 1, hop: 0, noOrigin: false });
          }
        });
        return;
      }

      const links = this.routeLinks();

      if (!links.length) {
        // Without location consent, keep the user's origin private. Show the
        // three stream types at the confirmed exit without inventing a map path.
        const exit = this.activeRouteNodeKeys().find((key) => this.isLocationAvailable(key));
        if (!exit) return;
        const point = this.projectLocation(LOCATIONS[exit], 1.018);
        if (point.z <= .015) return;
        const context = this.context;
        streams.forEach((stream, streamIndex) => {
          const phase = this.reducedMotion.matches ? .5 : ((time - this.trafficStartedAt) / (stream.duration * 2) + stream.phase) % 1;
          const orbit = 9 + streamIndex * 5;
          context.save();
          context.globalAlpha = .22;
          context.beginPath();
          context.arc(point.x, point.y, orbit, 0, TAU);
          context.strokeStyle = stream.color;
          context.lineWidth = 1;
          context.stroke();
          context.restore();
          for (let packet = 0; packet < (this.reducedMotion.matches ? 1 : 4); packet += 1) {
            const angle = (phase + packet / 4) * TAU;
            const x = point.x + Math.cos(angle) * orbit;
            const y = point.y + Math.sin(angle) * orbit;
            this.drawPacketDot(x, y, stream, packet === 0, .82);
            this.packetHits.push({ x, y, stream, fromKey: exit, toKey: exit, sequence: packet + 1, hop: 0, noOrigin: true });
          }
        });
        return;
      }

      const elapsed = Math.max(0, time - this.trafficStartedAt);
      const packetCount = this.reducedMotion.matches ? 1 : 5;
      streams.forEach((stream) => {
        const directedLinks = stream.direction === "reverse"
          ? links.slice().reverse().map((link) => [link[1], link[0]])
          : links;
        const lane = stream.lane;
        for (let packet = 0; packet < packetCount; packet += 1) {
          const progress = this.reducedMotion.matches
            ? .52
            : ((elapsed / (stream.duration * directedLinks.length) + packet / packetCount + stream.phase) % 1);
          const position = progress * directedLinks.length;
          const linkIndex = Math.min(directedLinks.length - 1, Math.floor(position));
          const amount = position - linkIndex;
          const [fromKey, toKey] = directedLinks[linkIndex];
          const point = this.projectLanePoint(fromKey, toKey, amount, lane);
          if (point.z <= -.02) continue;
          if (!this.reducedMotion.matches && packet === 0)
            this.drawPacketTrail(directedLinks, position, lane, stream, elapsed);
          this.drawPacketDot(point.x, point.y, stream, packet % 4 === 0, colors.material ? Math.min(1, elapsed / 280) : 1, .86 + (packet % 3) * .14);
          this.packetHits.push({ x: point.x, y: point.y, stream, fromKey, toKey, sequence: packet + 1, hop: linkIndex + 1, noOrigin: false });
        }
      });
    }

    drawPacketTrail(directedLinks, position, lane, stream, elapsed) {
      const context = this.context;
      const points = [];
      const linkCount = directedLinks.length;
      const trailLength = .13;
      const samples = 10;
      for (let step = samples; step >= 0; step -= 1) {
        // Keep the trail on the current pass. Wrapping its samples from the
        // first hop to the final hop draws a detached chord across the map.
        const sample = position - trailLength * step / samples;
        if (sample < 0 || sample >= linkCount) continue;
        const linkIndex = Math.floor(sample);
        const amount = sample - linkIndex;
        const [fromKey, toKey] = directedLinks[linkIndex];
        points.push(this.projectLanePoint(fromKey, toKey, amount, lane));
      }

      context.save();
      context.lineCap = "round";
      context.lineJoin = "round";
      context.shadowColor = stream.color;
      context.shadowBlur = 2;
      for (let index = 1; index < points.length; index += 1) {
        const from = points[index - 1], to = points[index];
        if (from.z <= -.02 || to.z <= -.02) continue;
        const intensity = index / (points.length - 1);
        context.beginPath();
        context.moveTo(from.x, from.y);
        context.lineTo(to.x, to.y);
        context.globalAlpha = intensity * .72;
        context.strokeStyle = intensity > .7 ? stream.bright : stream.color;
        context.lineWidth = .45 + intensity * .95;
        context.stroke();
      }
      context.restore();
    }

    drawPacketDot(x, y, stream, head, alpha, size = 1) {
      const context = this.context;
      const key = stream.color + "|" + stream.bright + "|" + head;
      let sprite = this.packetSprites.get(key);
      if (!sprite) {
        sprite = document.createElement("canvas");
        sprite.width = sprite.height = 48;
        const paint = sprite.getContext("2d");
        paint.scale(2, 2);
        const radius = head ? 2.25 : 1.72;
        const halo = paint.createRadialGradient(12, 12, .6, 12, 12, 5.7);
        halo.addColorStop(0, stream.color + "58");
        halo.addColorStop(1, stream.color + "00");
        paint.fillStyle = halo;
        paint.fillRect(4, 4, 16, 16);
        const sphere = paint.createRadialGradient(11, 10.8, .1, 12, 12, radius);
        sphere.addColorStop(0, "#FFFFFF");
        sphere.addColorStop(.32, stream.bright);
        sphere.addColorStop(1, stream.color);
        paint.beginPath();
        paint.arc(12, 12, radius, 0, TAU);
        paint.fillStyle = sphere;
        paint.shadowColor = stream.color;
        paint.shadowBlur = head ? 3 : 1.5;
        paint.fill();
        if (head) {
          paint.beginPath();
          paint.arc(11.3, 10.9, .5, 0, TAU);
          paint.fillStyle = "#FFFFFF";
          paint.fill();
        }
        this.packetSprites.set(key, sprite);
      }
      context.globalAlpha = alpha;
      context.drawImage(sprite, x - 12 * size, y - 12 * size, 24 * size, 24 * size);
      context.globalAlpha = 1;
    }

    findPacketAt(pointer, tolerance) {
      let nearest = null;
      let nearestDistance = tolerance;
      this.packetHits.forEach((packet) => {
        const distance = Math.hypot(packet.x - pointer.x, packet.y - pointer.y);
        if (distance < nearestDistance) { nearest = packet; nearestDistance = distance; }
      });
      return nearest;
    }

    findLineAt(pointer, tolerance) {
      let nearest = null;
      let closest = tolerance;
      this.routeHitSegments.forEach((segment) => {
        const dx = segment.b.x - segment.a.x, dy = segment.b.y - segment.a.y;
        const t = clamp(((pointer.x - segment.a.x) * dx + (pointer.y - segment.a.y) * dy) / Math.max(.001, dx * dx + dy * dy), 0, 1);
        const distance = Math.hypot(pointer.x - segment.a.x - dx * t, pointer.y - segment.a.y - dy * t);
        if (distance < closest) { closest = distance; nearest = { ...segment, isLine: true }; }
      });
      return nearest;
    }

    setHoveredTrafficStream(streamId) {
      const next = streamId || null;
      if (this.hoveredTrafficStream === next) return;
      this.hoveredTrafficStream = next;
      this.overlayDirty = true;
      this.start();
    }

    showTrafficHint() {
      const hint = this.root.querySelector("[data-traffic-hint]");
      if (!hint) return;
      hint.textContent = this.language === "en"
        ? "Double-click a line to inspect and highlight its flow"
        : "для описания потока нажмите на линию дважды";
      hint.hidden = false;
      clearTimeout(this.hintTimer);
      this.hintTimer = setTimeout(() => { hint.hidden = true; }, 4200);
    }

    resumeTraffic() {
      this.inspectingStream = null;
      this.root.classList.remove("is-inspecting");
      const mainPanel = this.root.querySelector(".home-panel-shell");
      const compactMode = this.root.classList.contains("is-zoomed") || this.root.classList.contains("is-immersive");
      mainPanel?.toggleAttribute("inert", compactMode);
      mainPanel?.setAttribute("aria-hidden", compactMode ? "true" : "false");
      this.hoveredTrafficStream = null;
      const inspector = this.root.querySelector("[data-traffic-inspector]");
      if (inspector) {
        const restoreFocus = inspector.contains(document.activeElement);
        inspector.hidden = true;
        if (restoreFocus) this.canvas.focus({ preventScroll: true });
      }
      this.overlayDirty = true;
      this.start();
    }

    showTrafficInspector(line) {
      const inspector = this.root.querySelector("[data-traffic-inspector]");
      if (!inspector) return;
      const english = this.language === "en";
      const placeName = (key) => key === "user" ? this.copy(this.userLocation?.city || (english ? "Your network" : "ваша сеть")) : this.copy(LOCATIONS[key]?.city || key);
      const from = line.stream.direction === "reverse" ? line.toKey : line.fromKey;
      const to = line.stream.direction === "reverse" ? line.fromKey : line.toKey;
      const explanations = english ? {
        upload: "Requests and data travel from your device to the exit node: opening a page, sending a message or uploading a file.",
        download: "Responses travel back to your device: page content, incoming messages and downloaded files.",
        control: "Small service exchanges keep a connection working. DNS resolves names; other control messages coordinate the tunnel."
      } : {
        upload: "запросы и данные идут от устройства к выходному узлу: открытие страницы, отправка сообщения или загрузка файла на сервер.",
        download: "ответы возвращаются к устройству: содержимое страниц, входящие сообщения и скачиваемые файлы.",
        control: "небольшие служебные обмены поддерживают соединение. dns определяет адрес по имени, остальные сообщения согласуют работу туннеля."
      };
      inspector.style.setProperty("--traffic-accent", line.stream.color);
      inspector.querySelector("[data-inspector-kind]").textContent = english ? "flow highlighted" : "поток выделен";
      inspector.querySelector("[data-inspector-title]").textContent = line.stream.label.toLowerCase();
      inspector.querySelector("[data-inspector-path]").textContent = placeName(from) + " → " + placeName(to);
      inspector.querySelector("[data-inspector-body]").textContent = explanations[line.stream.id];
      inspector.querySelector("[data-inspector-item]").textContent = english ? "Only this flow is highlighted on the map" : "на карте выделен только этот поток";
      inspector.querySelector("[data-inspector-note]").textContent = english
        ? "The moving points illustrate traffic direction; packet contents are not captured."
        : "движущиеся точки показывают направление потока. содержимое пакетов не считывается.";
      const resume = inspector.querySelector("[data-inspector-resume]");
      resume.textContent = english ? "Show all traffic lines" : "показать все линии";
      resume.onclick = () => this.resumeTraffic();
      const opening = inspector.hidden;
      this.root.classList.add("is-inspecting");
      const mainPanel = this.root.querySelector(".home-panel-shell");
      mainPanel?.setAttribute("inert", "");
      mainPanel?.setAttribute("aria-hidden", "true");
      inspector.hidden = false;
      this.placeTrafficInspector(inspector);
      if (opening) {
        inspector.animate(this.reducedMotion.matches
          ? [{ opacity: .35 }, { opacity: 1 }]
          : [{ opacity: 0, transform: "translateY(8px) scale(.98)" }, { opacity: 1, transform: "translateY(0) scale(1)" }],
          { duration: 200, easing: "cubic-bezier(.23,1,.32,1)" });
        resume.focus({ preventScroll: true });
      }
      const hint = this.root.querySelector("[data-traffic-hint]");
      if (hint) hint.hidden = true;
    }

    placeTrafficInspector(inspector) {
      const width = inspector.offsetWidth, height = inspector.offsetHeight;
      const candidates = [{ x: 22, y: Math.max(70, this.height - height - 86) }, { x: 22, y: 70 }];
      if (this.width >= 1180) candidates.unshift({ x: this.width - width - 64, y: Math.max(70, (this.height - height) / 2) });
      if (this.root.classList.contains("is-zoomed") || this.root.classList.contains("is-immersive"))
        candidates.push({ x: Math.max(22, this.width - width - 22), y: 70 });
      for (const candidate of candidates) {
        candidate.score = Object.values(this.projectedNodes).reduce((score, point) => {
          if (point.z <= 0) return score;
          const overlapX = Math.max(0, Math.min(candidate.x + width, point.x + 100) - Math.max(candidate.x, point.x - 100));
          const overlapY = Math.max(0, Math.min(candidate.y + height, point.y + 44) - Math.max(candidate.y, point.y - 44));
          return score + overlapX * overlapY;
        }, 0);
      }
      candidates.sort((a, b) => a.score - b.score);
      inspector.style.left = candidates[0].x + "px";
      inspector.style.top = candidates[0].y + "px";
      inspector.style.bottom = "auto";
    }

    renderOverlay(colors) {
      const liveContext = this.context;
      this.context = this.overlayContext;
      try {
        this.context.clearRect(0, 0, this.width, this.height);
        this.drawRoutes(colors);
        this.drawNodes(colors);
      } finally {
        this.context = liveContext;
      }
      this.overlayDirty = false;
    }

    activeRouteNodeKeys() {
      let baseNodes;
      if (this.trafficActive) {
        baseNodes = ROUTES[this.autoExitRouteKey]?.nodes || ROUTES[this.route]?.nodes || [];
      } else if (this.route === "auto") {
        if (this.autoExitRouteKey && ROUTES[this.autoExitRouteKey]) baseNodes = ROUTES[this.autoExitRouteKey].nodes;
        else {
          const key = this.autoExitCountry?.toLowerCase();
          baseNodes = key && this.availableLocationKeys.has(key) ? [key] : [];
        }
      } else {
        baseNodes = ROUTES[this.route]?.nodes || [];
      }
      if (!baseNodes.length || !this.routeHops.length) return baseNodes;
      const hops = this.routeHops.filter((hop) => LOCATIONS[hop] && !baseNodes.includes(hop));
      return hops.length ? [...hops, ...baseNodes] : baseNodes;
    }

    drawNode(key, location, colors, kind) {
      const context = this.context;
      const projected = this.projectLocation(location, 1.008);
      this.projectedNodes[key] = projected;
      if (projected.z <= 0.015) return;
      const isUser = kind === "user";
      const isExit = !isUser && this.activeRouteNodeKeys().includes(key);
      const isCandidate = !isUser && !isExit && ((this.route === "auto" && ROUTES.auto.nodes.includes(key)) || this.availableLocationKeys.has(key));
      const hovered = this.hovered === key;

      if (colors.material) {
        const radius = hovered ? 4.2 : isUser ? 3.4 : isExit ? 3.6 : 2.6;
        context.save();
        context.beginPath();
        context.arc(projected.x, projected.y, radius, 0, TAU);
        context.fillStyle = colors.node;
        context.shadowColor = colors.node;
        context.shadowBlur = hovered ? 6 : isExit || isUser ? 4 : 3;
        context.fill();
        context.shadowBlur = 0;
        context.lineWidth = 1;
        context.strokeStyle = hovered || isExit || isUser ? colors.borderHot : colors.border;
        context.stroke();
        context.restore();
        return;
      }
      let nodeFill = "#60A5FA";
      let nodeStroke = "#93C5FD";
      let haloColor = "rgba(96, 165, 250, 0.18)";
      let nodeRadius = 3.8;

      if (hovered) {
        nodeFill = "#FFFFFF";
        nodeStroke = "#FFFFFF";
        haloColor = "rgba(255, 255, 255, 0.4)";
        nodeRadius = 5.6;
      } else if (isUser) {
        nodeFill = "#38BDF8";
        nodeStroke = "#BAE6FD";
        haloColor = "rgba(56, 189, 248, 0.32)";
        nodeRadius = 5.0;
      } else if (isExit) {
        nodeFill = "#10B981";
        nodeStroke = "#6EE7B7";
        haloColor = "rgba(16, 185, 129, 0.35)";
        nodeRadius = 5.0;
      } else if (isCandidate) {
        nodeFill = "#60A5FA";
        nodeStroke = "#93C5FD";
        haloColor = "rgba(96, 165, 250, 0.18)";
        nodeRadius = 3.8;
      }

      const outer = (hovered || isUser || isExit) ? (hovered ? 13 : 9) : (isCandidate ? 6 : 0);
      if (outer) {
        context.beginPath();
        context.arc(projected.x, projected.y, outer, 0, TAU);
        context.fillStyle = haloColor;
        context.fill();
      }
      context.beginPath();
      context.arc(projected.x, projected.y, nodeRadius, 0, TAU);
      context.fillStyle = nodeFill;
      context.shadowColor = nodeFill;
      context.shadowBlur = hovered ? 18 : isUser || isExit ? 12 : 5;
      context.fill();
      context.shadowBlur = 0;

      context.beginPath();
      context.arc(projected.x, projected.y, nodeRadius, 0, TAU);
      context.lineWidth = isUser || isExit || hovered ? 1.6 : 1.2;
      context.strokeStyle = nodeStroke;
      context.stroke();
    }

    drawLabel(key, colors, occupied) {
      const point = this.projectedNodes[key];
      if (!point || point.z <= 0.05) {
        if (this.domLabels && this.domLabels.has(key)) {
          this.domLabels.get(key).style.display = "none";
        }
        return;
      }
      if (point.x < -120 || point.x > this.width + 120 || point.y < -120 || point.y > this.height + 120) {
        if (this.domLabels && this.domLabels.has(key)) {
          this.domLabels.get(key).style.display = "none";
        }
        return;
      }
      if (this.annotationFilter && key !== "user" && !this.annotationFilter.has(key)) return;
      if (this.trafficActive && key !== "user" && !this.activeRouteNodeKeys().includes(key)) return;

      const isUser = key === "user";
      const isExit = !isUser && this.activeRouteNodeKeys().includes(key);
      const active = isUser || isExit;
      const isHovered = this.hovered === key;
      if (colors.material && !active && this.route !== "auto" && !isHovered) return;
      const context = this.context;
      const location = isUser ? this.userLocation : LOCATIONS[key];
      if (!location) return;

      const compact = this.width < 820;
      const countryNames = { RU: "россия", NL: "нидерланды", DE: "германия", FI: "финляндия", IT: "италия" };
      
      const home = window.deyttHomePresentation;
      const selected = colors.material && isExit && home?.countryCode?.toLowerCase() === key;
      const title = isUser
        ? (this.copy(location.city) || this.copy("ваша сеть"))
        : (selected && home.city) || this.copy(location.city || location.country);
      const country = (selected && home.country) || this.copy(location.country);
      const meta = isUser
        ? this.copy(countryNames[location.country?.toUpperCase()] || location.country || "вход в сеть")
        : title.toLowerCase() === country.toLowerCase() ? ""
        : country;

      const materialLabel = Boolean(colors.material);
      const height = materialLabel ? (meta ? 31 : 23) : 34;
      const fontFamily = this.options.labelFontFamily || '"Segoe UI", sans-serif';

      this._labelWidthCache = this._labelWidthCache || new Map();
      const cacheKey = `${key}_${compact ? 1 : 0}_${materialLabel ? 1 : 0}_${title}_${meta}`;
      let width = this._labelWidthCache.get(cacheKey);
      if (!width) {
        context.save();
        context.font = `600 ${materialLabel ? 11 : 11.5}px ` + fontFamily;
        const titleWidth = context.measureText(title).width;
        context.font = `500 ${materialLabel ? 9 : 9.5}px ` + fontFamily;
        const metaWidth = meta ? context.measureText(meta).width : 0;
        context.restore();
        const textWidth = Math.max(titleWidth, metaWidth);
        width = Math.round(textWidth + (materialLabel ? 18 : 35));
        this._labelWidthCache.set(cacheKey, width);
      }

      // Smooth horizon dissolve as node approaches the curved edge of the globe
      const horizonFade = clamp((point.z - 0.05) / 0.17, 0, 1);
      const totalAlpha = (active || isHovered ? 0.95 : 0.75) * horizonFade;

      const preferredOffset = (compact ? COMPACT_LABEL_OFFSETS[key] : LABEL_OFFSETS[key]) || { x: 22, y: -22, align: "left" };
      const candidates = [];
      const seenOffsets = new Set();
      const addCandidate = (candidate) => {
        if (!candidate) return;
        const id = `${candidate.x}:${candidate.y}:${candidate.align}`;
        if (seenOffsets.has(id)) return;
        seenOffsets.add(id);
        const left = clamp(point.x + candidate.x - (candidate.align === "right" ? width : 0),
          8, Math.max(8, this.width - width - 8));
        const top = clamp(point.y + candidate.y - height / 2, 8, Math.max(8, this.height - height - 8));
        candidates.push({ ...candidate, left, top });
      };
      addCandidate(this.labelPlacements.get(key));
      addCandidate(preferredOffset);
      const originLabel = key === "ru" && /^(уфа|ufa)(?:$|[,\s])/i.test(String(this.userLocation?.city || ""))
        ? occupied.find(box => box.key === "user") : null;
      if (originLabel) {
        const y = originLabel.top - height / 2 - 8 - point.y;
        addCandidate({ x: preferredOffset.x, y, align: preferredOffset.align });
        addCandidate({ x: -22, y, align: "right" });
      }
      for (const align of [preferredOffset.align, preferredOffset.align === "right" ? "left" : "right"]) {
        const x = align === preferredOffset.align
          ? preferredOffset.x
          : align === "right" ? -22 : 22;
        for (const y of [0, preferredOffset.y, -42, 42, -84, 84, -126, 126, -168, 168])
          addCandidate({ x, y, align });
      }
      const collides = (candidate) => (originLabel && candidate.top + height + 8 > originLabel.top) || occupied.some(box =>
        candidate.left < box.left + box.width + 8 && candidate.left + width + 8 > box.left &&
        candidate.top < box.top + box.height + 8 && candidate.top + height + 8 > box.top);
      const offset = candidates.find(candidate => !collides(candidate));
      if (!offset) {
        this.labelPlacements.delete(key);
        const el = this.domLabels?.get(key);
        if (el) {
          el.style.display = "none";
          el._currentDisplay = "none";
        }
        return;
      }
      this.labelPlacements.set(key, { x: offset.x, y: offset.y, align: offset.align });

      // Sub-pixel precision: DO NOT round left, top, endX, endY!
      // This eliminates accordion stretching of the leader line and sub-pixel snapping jitter.
      const left = offset.left;
      const top = offset.top;
      const endX = offset.align === "right" ? left + width : left;
      const endY = top + height / 2;

      // Draw rigid, perfectly locked leader line on canvas
      const leaderColor = colors.material ? colors.labelLeader : isHovered ? "#FFFFFF" : isUser ? "#38BDF8" : isExit ? "#34D399" : "#60A5FA";
      context.save();
      context.beginPath();
      context.moveTo(point.x, point.y);
      context.lineTo(endX, endY);
      context.strokeStyle = leaderColor;
      context.lineWidth = active || isHovered ? 1.1 : 0.85;
      context.globalAlpha = totalAlpha;
      context.stroke();

      context.beginPath();
      context.arc(point.x, point.y, 1.8, 0, TAU);
      context.fillStyle = leaderColor;
      context.globalAlpha = totalAlpha;
      context.fill();
      context.restore();

      const labelBox = { key, left, top, width, height, leader: [point, { x: endX, y: endY }] };
      occupied.push(labelBox);
      this.labelBoxes.push(labelBox);

      // 1:1 Synchronous hardware-accelerated True Liquid Glass DOM Annotation
      if (this.labelContainer) {
        let el = this.domLabels.get(key);
        if (!el) {
          el = document.createElement("div");
          el.className = "atlas-glass-label";
          el.setAttribute("data-label-key", key);
          let labelPress = null;
          el.onpointerdown = (e) => {
            labelPress = { x: e.clientX, y: e.clientY };
          };
          el.onclick = (e) => {
            e.stopPropagation();
            const moved = labelPress
              ? Math.hypot(e.clientX - labelPress.x, e.clientY - labelPress.y)
              : 0;
            labelPress = null;
            if (moved > 5 || this.dragDistance > 6 || this.dragging || Math.abs(this.velocityLon) > 0.05) return;
            // Never switch VPN routes or disconnect tunnel from globe clicks; only focus view cleanly.
            if (key !== "user" && typeof this.focusMeasurement === "function") {
              this.focusMeasurement(key);
            }
          };
          el.onpointerenter = () => {
            this.setHovered(key);
          };
          el.onpointerleave = () => {
            if (this.hovered === key) this.setHovered(null);
          };
          this.labelContainer.appendChild(el);
          this.domLabels.set(key, el);
        }

        this.activeLabelsThisFrame.add(key);

        const newClass = "atlas-glass-label" +
          (materialLabel && !meta ? " is-single-line" : "") +
          (isUser ? " is-user" : "") +
          (isExit ? " is-exit" : "") +
          (isHovered ? " is-hovered" : "") +
          (offset.align === "right" ? " is-align-right" : "");
        if (el.className !== newClass) {
          el.className = newClass;
        }

        if (el._title !== title || el._meta !== meta) {
          el.innerHTML = '<span class="atlas-glass-label__pip"></span><div class="atlas-glass-label__col"><span class="atlas-glass-label__title"></span><span class="atlas-glass-label__country"></span></div>';
          el.querySelector(".atlas-glass-label__title").textContent = title;
          el.querySelector(".atlas-glass-label__country").textContent = meta || "";
          el._title = title;
          el._meta = meta;
        }

        if (horizonFade <= 0.02) {
          if (el._currentDisplay !== "none") {
            el.style.display = "none";
            el._currentDisplay = "none";
          }
        } else {
          if (el._currentDisplay !== "inline-flex") {
            el.style.display = "inline-flex";
            el._currentDisplay = "inline-flex";
          }
          const widthVal = width + "px";
          if (el._currentWidth !== widthVal) {
            el.style.width = widthVal;
            el._currentWidth = widthVal;
          }
          const transformVal = `translate3d(${left.toFixed(2)}px, ${top.toFixed(2)}px, 0)`;
          if (el._currentTransform !== transformVal) {
            el.style.transform = transformVal;
            el._currentTransform = transformVal;
          }
          const opacityVal = (isHovered ? 1 : horizonFade).toFixed(2);
          if (el._currentOpacity !== opacityVal) {
            el.style.opacity = opacityVal;
            el._currentOpacity = opacityVal;
          }
        }
      }
    }

    drawNodes(colors) {
      this.projectedNodes = {};
      this.activeLabelsThisFrame = new Set();
      LOCATION_ORDER.forEach((key) => {
        if (this.trafficActive && this.isLocalBypass()) return;
        if (this.isLocationAvailable(key)) this.drawNode(key, LOCATIONS[key], colors, "server");
      });
      if (this.userLocation) this.drawNode("user", this.userLocation, colors, "user");
      this.labelBoxes = [];
      const occupied = (this.occupiedObstacles || this.updateOccupiedObstacles()).slice();
      const labelOrder = [];
      const addLabel = (key) => { if (key && !labelOrder.includes(key)) labelOrder.push(key); };
      if (this.userLocation) addLabel("user");
      this.activeRouteNodeKeys().forEach(addLabel);
      LOCATION_ORDER.slice().sort((a, b) => (this.projectedNodes[a]?.y || 0) - (this.projectedNodes[b]?.y || 0)).forEach((key) => {
        if (this.isLocationAvailable(key)) addLabel(key);
      });
      addLabel(this.hovered);
      labelOrder.forEach((key) => {
        if (key === "user" ? this.userLocation : this.isLocationAvailable(key))
          this.drawLabel(key, colors, occupied);
      });

      // Hide any DOM label not active on this frame
      if (this.domLabels) {
        this.domLabels.forEach((el, key) => {
          if (!this.activeLabelsThisFrame.has(key)) {
            if (el._currentDisplay !== "none") {
              el.style.display = "none";
              el._currentDisplay = "none";
            }
          }
        });
      }
    }

    renderStatic(colors) {
      const liveContext = this.context;
      const context = this.staticContext;
      const liveZoom = this.zoom;
      const liveX = this.centerX, liveY = this.centerY;
      this.staticCamera = { zoom: this.zoom, x: this.centerX, y: this.centerY };
      this.context = context;
      try {
        const padding = this.staticPadding || 0;
        context.clearRect(-padding, -padding, this.width + padding * 2, this.height + padding * 2);
        this.drawSphere(colors);
        context.save();
        context.beginPath();
        const clipRadius = this.radius * this.zoom - .5;
        if (clipRadius > 0) {
          context.arc(this.centerX, this.centerY, clipRadius, 0, TAU);
          context.clip();
          this.drawBorders(colors);
          if (colors.graphite && clipRadius > 0) {
            // One broad light source across ocean, continents and borders.
            // Static geometry is shaded before live routes and markers are drawn.
            const x = this.centerX;
            const y = this.centerY;
            const r = clipRadius;
            const shade = context.createRadialGradient(x - .39 * r, y - .48 * r, .17 * r, x - .23 * r, y - .30 * r, 1.42 * r);
            shade.addColorStop(0, "rgba(5,5,5,0)");
            shade.addColorStop(.5, colors.material ? "rgba(5,5,5,.025)" : "rgba(5,5,5,.12)");
            shade.addColorStop(.83, colors.material ? "rgba(5,5,5,.10)" : "rgba(5,5,5,.52)");
            shade.addColorStop(1, colors.material ? "rgba(5,5,5,.30)" : "rgba(5,5,5,.95)");
            context.fillStyle = shade;
            context.fillRect(x - r, y - r, 2 * r, 2 * r);
          }
        }
        context.restore();
      } finally {
        this.context = liveContext;
        this.zoom = liveZoom;
        this.centerX = liveX;
        this.centerY = liveY;
      }
      this.staticDirty = false;
      this.staticRenderCount += 1;
    }

    placeStaticCanvas() {
      if (!this.staticCamera) return;
      const scale = this.zoom / this.staticCamera.zoom;
      const x = this.centerX - this.staticCamera.x * scale;
      const y = this.centerY - this.staticCamera.y * scale;
      if (Math.abs(scale - 1) < 0.001 && Math.abs(x) < 0.1 && Math.abs(y) < 0.1) {
        if (this.staticCanvas.style.transform !== "") {
          this.staticCanvas.style.transform = "";
        }
        return;
      }
      this.staticCanvas.style.transformOrigin = `${this.staticPadding || 0}px ${this.staticPadding || 0}px`;
      this.staticCanvas.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
    }

    render(time) {
      this.frame = 0;
      if (!this.hostActive || !this.visible || document.hidden || !this.width) return;
      const wasCameraMoving = this.cameraMoving;
      const cameraMoving = this.dragging || Math.abs(this.velocityLon) > .001 || Math.abs(this.velocityLat || 0) > .001 || Math.abs(this.targetCenterY - this.centerY) > .5 || Math.abs(this.targetCenterX - this.centerX) > .5 || Math.abs(this.targetZoom - this.zoom) > .006 || Math.abs(this.targetLon - this.centerLon) > .06 || Math.abs(this.targetLat - this.centerLat) > .06;
      this.cameraMoving = cameraMoving;
      if (cameraMoving !== this.interactionQuality) this.setInteractionQuality(cameraMoving);
      const elapsed = this.lastFrame ? time - this.lastFrame : 16;
      const delta = Math.min(48, elapsed);
      this.lastFrame = time;
      const previousLon = this.centerLon;
      const previousLat = this.centerLat;
      const previousZoom = this.zoom;
      const previousCenterX = this.centerX;
      const previousCenterY = this.centerY;
      this.centerX = mix(this.centerX, this.targetCenterX, this.reducedMotion.matches ? 1 : 1 - Math.exp(-Math.max(1, delta) / ZOOM_EASE_MS));
      this.centerY = mix(this.centerY, this.targetCenterY, this.reducedMotion.matches ? 1 : 1 - Math.exp(-Math.max(1, delta) / ZOOM_EASE_MS));
      if (Math.abs(this.targetCenterX - this.centerX) < .1) this.centerX = this.targetCenterX;
      if (Math.abs(this.targetCenterY - this.centerY) < .1) this.centerY = this.targetCenterY;
      if (!this.dragging) {
        if (Math.abs(this.velocityLon) > 0.001 || Math.abs(this.velocityLat || 0) > 0.001) {
          // Direct Newtonian glide in zero-gravity: frameScale accounts for variable display refresh (60Hz, 120Hz, 144Hz)
          const frameScale = Math.min(3, Math.max(0.1, delta / 16.667));
          this.centerLon += this.velocityLon * frameScale;
          if (this.velocityLat) {
            this.centerLat = clamp(this.centerLat + this.velocityLat * frameScale, -62, 72);
          }
          this.targetLon = this.centerLon;
          this.targetLat = this.centerLat;

          // Float like in zero-gravity: continuous exponential decay ensures 60-144+ FPS smoothness
          const friction = Math.exp(-2.2 * delta / 1000);
          this.velocityLon *= friction;
          if (this.velocityLat) {
            this.velocityLat *= friction;
            if (Math.abs(this.velocityLat) < 0.002) this.velocityLat = 0;
          }
          if (Math.abs(this.velocityLon) < 0.002) this.velocityLon = 0;
        } else {
          // Target easing (when clicking a route/node, smooth camera glide to destination)
          const panBlend = this.reducedMotion.matches ? 1 : (1 - Math.exp(-Math.max(1, delta) / PAN_EASE_MS));
          this.centerLon = mix(this.centerLon, this.targetLon, panBlend);
          this.centerLat = mix(this.centerLat, this.targetLat, panBlend);
          if (Math.abs(this.targetLon - this.centerLon) < 0.005) this.centerLon = this.targetLon;
          if (Math.abs(this.targetLat - this.centerLat) < 0.005) this.centerLat = this.targetLat;
        }
      }
      const zoomBlend = this.reducedMotion.matches ? 1 : 1 - Math.exp(-Math.max(1, delta) / ZOOM_EASE_MS);
      this.zoom = mix(this.zoom, this.targetZoom, zoomBlend);
      // The animation loop intentionally stops at these same visual
      // tolerances. Snap the final sub-pixel remainder now so the next hover
      // cannot wake the camera and force a needless geography redraw.
      if (Math.abs(this.targetZoom - this.zoom) < .002) this.zoom = this.targetZoom;
      // Rotation changes the 3D perspective, so it requires static geography redraw.
      if (Math.abs(this.centerLon - previousLon) > .0001 || Math.abs(this.centerLat - previousLat) > .0001) {
        this.markMapDirty();
      } else if (Math.abs(this.centerY - previousCenterY) > .001 || Math.abs(this.centerX - previousCenterX) > .001 || Math.abs(this.zoom - previousZoom) > .0001) {
        // Zoom and pan are smoothly handled by GPU CSS transform in placeStaticCanvas(); only the overlay labels/particles update.
        this.overlayDirty = true;
      }
      if (this.staticCamera) {
        const scale = this.zoom / this.staticCamera.zoom;
        const x = this.centerX - this.staticCamera.x * scale;
        const y = this.centerY - this.staticCamera.y * scale;
        const pad = this.staticPadding || 0;
        const uncovered = (x - pad * scale) > 0.5 ||
          (y - pad * scale) > 0.5 ||
          (x + (this.width + pad) * scale) < this.width - 0.5 ||
          (y + (this.height + pad) * scale) < this.height - 0.5;
        const affineSettled = Math.abs(this.targetZoom - this.zoom) < 0.002 && Math.abs(this.targetCenterX - this.centerX) < 0.1 && Math.abs(this.targetCenterY - this.centerY) < 0.1;
        // Re-rasterize static layer crisply once zoom/pan settles, if scale deviates too far,
        // or immediately before CSS zoom/pan exposes an uncovered edge of the cached canvas.
        if (uncovered || (affineSettled && (scale !== 1 || x !== 0 || y !== 0)) || (wasCameraMoving && !cameraMoving) || scale < 0.8 || scale > 1.35) {
          this.staticDirty = true;
        }
      }
      this.currentBasis = this.basis();
      this.context.clearRect(0, 0, this.width, this.height);
      const colors = this.colors();
      if (this.staticDirty) this.renderStatic(colors);
      this.placeStaticCanvas();
      if (this.overlayDirty) this.renderOverlay(colors);
      // The browser composites the two persistent map layers. Only particle
      // pixels change on this canvas; no full globe bitmap copy per frame.
      if ((this.autoSelecting || this.trafficActive) && !this.reducedMotion.matches) {
        const selecting = this.autoSelecting && this.route === "auto";
        const keys = this.isLocalBypass()
          ? (this.userLocation ? ["user"] : [])
          : (selecting ? ROUTES.auto.nodes : this.activeRouteNodeKeys())
              .filter(key => this.availableLocationKeys.has(key));
        keys.forEach((key, index) => {
          const pulse = ((time || performance.now()) / (selecting ? 1600 : 2600) + index * .23) % 1;
          const point = this.projectedNodes[key];
          if (!point || point.z <= .03) return;
          this.context.save();
          this.context.globalAlpha = Math.sin(pulse * Math.PI) * (selecting ? .85 : .55);
          this.context.beginPath(); this.context.arc(point.x, point.y, 6 + pulse * (selecting ? 13 : 10), 0, TAU);
          this.context.strokeStyle = this.isLocalBypass() ? "#34D399" : colors.node; this.context.lineWidth = 3.8; this.context.stroke();
          this.context.strokeStyle = colors.nodeCore; this.context.lineWidth = 2; this.context.stroke();
          this.context.restore();
        });
      }
      if (this.trafficActive) this.drawTraffic(colors, time || performance.now());
      else this.packetHits = [];
      this.renderCount += 1;
      // Complete one final frame after easing snaps to its target. This also
      // clears the moving state when reduced motion completes in a single step.
      if (this.dragging || cameraMoving || Math.abs(this.targetCenterY - this.centerY) > .1 || Math.abs(this.targetCenterX - this.centerX) > .1 || Math.abs(this.targetLon - this.centerLon) > .01 || Math.abs(this.targetLat - this.centerLat) > .01 || Math.abs(this.targetZoom - this.zoom) > .002 || Math.abs(this.velocityLon) > .001 || Math.abs(this.velocityLat || 0) > .001 || ((this.trafficActive && this.trafficPausedAt == null || this.autoSelecting) && !this.reducedMotion.matches)) this.start();
    }

    spinImpulse(speed = 4.5, latSpeed = 0) {
      this.velocityLon = speed;
      this.velocityLat = latSpeed;
      this.targetLon = this.centerLon;
      this.targetLat = this.centerLat;
      this.start();
    }

    start() {
      if (!this.frame && this.hostActive && this.visible && !document.hidden) this.frame = requestAnimationFrame((time) => this.render(time));
    }

    setHostActive(active) {
      if (this.hostActive === Boolean(active)) return;
      this.hostActive = Boolean(active);
      if (!this.hostActive) {
        if (this.frame) cancelAnimationFrame(this.frame);
        this.frame = 0;
        this.lastFrame = 0;
        this.dragging = false;
        this.activePointers.forEach((_, id) => {
          try { if (this.canvas.hasPointerCapture(id)) this.canvas.releasePointerCapture(id); } catch (_) { /* Native host may already be hidden. */ }
        });
        this.activePointers.clear();
        this.velocityLon = 0;
        this.hovered = null;
        this.hoveredTrafficStream = null;
        this.overlayDirty = true;
        if (this.tooltip) this.tooltip.hidden = true;
        clearTimeout(this.hintTimer);
        const hint = this.root.querySelector("[data-traffic-hint]");
        if (hint) hint.hidden = true;
        this.hostPausedAt = performance.now();
      } else {
        if (this.hostPausedAt && this.trafficActive) {
          const hiddenDuration = performance.now() - this.hostPausedAt;
          this.trafficStartedAt += hiddenDuration;
          if (this.trafficPausedAt != null) this.trafficPausedAt += hiddenDuration;
        }
        this.hostPausedAt = null;
        this.lastFrame = 0;
        this.resize();
        this.start();
      }
    }

    resumeHost() {
      this.setHostActive(true);
      if (this.frame) cancelAnimationFrame(this.frame);
      this.frame = 0;
      this.lastFrame = 0;
      this.visible = true;
      this.staticDirty = true;
      this.overlayDirty = true;
      this.resize();
      this.start();
      this.render(performance.now());
    }

    updateHover(pointer) {
      const line = this.findLineAt(pointer, 12);
      this.setHoveredTrafficStream(line?.stream.id);
      let nearest = null;
      let nearestDistance = 30;
      Object.keys(this.projectedNodes).forEach((key) => {
        const point = this.projectedNodes[key];
        if (!point || point.z <= 0.015) return;
        const distance = Math.hypot(point.x - pointer.x, point.y - pointer.y);
        if (distance < nearestDistance) { nearest = key; nearestDistance = distance; }
      });
      this.setHovered(nearest);
      this.canvas.style.cursor = line || nearest ? "pointer" : this.dragging ? "grabbing" : "grab";
    }

    setHovered(key) {
      if (this.hovered === key) return;
      this.hovered = key;
      if (this.tooltip) this.tooltip.hidden = true;
      this.overlayDirty = true;
      this.start();
    }

    setRoute(key, announce) {
      if (!ROUTES[key]) return;
      if (this.routeInitialized && this.route === key) return;
      if (this.variant === "showcase" && announce !== false) this.showcaseFocused = true;
      const routeChanged = !this.routeInitialized || this.route !== key;
      if (routeChanged && this.inspectingStream != null) this.resumeTraffic();
      this.route = key;
      this.routeInitialized = true;
      if (routeChanged) this.labelPlacements.clear();
      this.markMapDirty();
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
      if (this.language === nextLanguage) return;
      if (this.language !== nextLanguage) this.labelPlacements.clear();
      this.language = nextLanguage;
      document.documentElement.lang = this.language;
      document.title = (this.language === "en" ? "deytt network map" : "карта сети deytt").toLowerCase();
      const hint = this.root.querySelector(".network-atlas__hint");
      const loader = this.root.querySelector(".network-atlas__loader");
      if (hint) hint.textContent = (this.language === "en" ? "drag · pinch to zoom" : "потяните · два пальца — масштаб").toLowerCase();
      if (loader) loader.textContent = (this.language === "en" ? "loading map" : "загружаю карту").toLowerCase();
      this.renderRouteCopy();
      this.markMapDirty();
      this.start();
    }

    setAnnotationFilter(keys) {
      this.annotationFilter = keys == null ? null : new Set(keys);
      this.overlayDirty = true;
      this.start();
    }

    setRouteHops(hops) {
      const next = (Array.isArray(hops) ? hops : [])
        .map((key) => String(key || "").trim().toLowerCase())
        .filter((key) => Boolean(key) && Boolean(LOCATIONS[key]));
      if (JSON.stringify(this.routeHops) === JSON.stringify(next)) return;
      this.routeHops = next;
      this.labelPlacements.clear();
      this.focusRoute();
      this.markMapDirty();
      this.start();
    }

    setAvailableLocations(keys) {
      const next = new Set((Array.isArray(keys) ? keys : []).map((key) => String(key).toLowerCase()).filter((key) => LOCATION_ORDER.includes(key)));
      const changed = next.size !== this.availableLocationKeys.size || Array.from(next).some((key) => !this.availableLocationKeys.has(key));
      if (!changed) return;
      this.availableLocationKeys = next;
      this.labelPlacements.clear();
      this.focusRoute();
      this.markMapDirty();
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
      this.labelPlacements.clear();
      // The first origin fix (or an explicit removal) may change the useful
      // framing. Later IP-location refreshes update the endpoint in place so
      // a small geolocation correction cannot make the whole atlas jump.
      if (previousLocation == null || nextLocation == null || previousLocation.custom || nextLocation.custom) this.focusRoute();
      this.markMapDirty();
      this.start();
    }

    setAutoExitCountry(countryCode) {
      const nextCountry = String(countryCode || "").toUpperCase();
      const nextKey = this.availableLocationKeys.has(nextCountry.toLowerCase())
        ? nextCountry
        : null;
      if (this.autoExitCountry === nextKey) return;
      this.autoExitCountry = nextKey;
      this.markMapDirty();
      this.start();
    }

    setActiveAutoRoute(routeKey) {
      const requestedKey = String(routeKey || "").toLowerCase();
      const nextRouteKey = (requestedKey === "ru-de" || this.availableLocationKeys.has(requestedKey))
        ? requestedKey
        : null;
      if (this.autoExitRouteKey === nextRouteKey) return;
      this.autoExitRouteKey = nextRouteKey;
      if ((this.trafficActive || this.route === "auto") && nextRouteKey) this.focusRoute();
      // Egress metadata changes the active endpoint, never the user's camera
      // after an active route is selected. The first active route update frames
      // the actual path; later country corrections only refresh its marker.
      this.markMapDirty();
      this.start();
    }

    setTrafficActive(active) {
      const next = Boolean(active);
      if (this.trafficActive === next) return;
      this.trafficActive = next;
      this.trafficStartedAt = next ? performance.now() : 0;
      this.labelPlacements.clear();
      this.overlayDirty = true;
      if (!next && this.inspectingStream != null) this.resumeTraffic();
      this.start();
    }

    focusRoute() {
      const localBypass = this.isLocalBypass();
      const focusNodes = localBypass
        ? []
        : this.variant === "observatory"
          ? LOCATION_ORDER
          : this.trafficActive
            ? this.activeRouteNodeKeys()
          : this.route === "auto" && this.activeRouteNodeKeys().length
            ? this.activeRouteNodeKeys()
            : (ROUTES[this.route] || ROUTES.auto).nodes;
      const routeNodes = focusNodes
        .filter((key) => this.isLocationAvailable(key));
      const routeLocations = routeNodes.map((key) => LOCATIONS[key]);
      const locations = routeLocations.slice();
      if (this.userLocation) locations.push(this.userLocation);
      if (!locations.length) {
        if (!localBypass) return;
        locations.push({ lat: 54, lon: 68 });
      }
      const originKey = this.userLocation
        ? Math.round(this.userLocation.lat * 5) / 5 + ":" + Math.round(this.userLocation.lon * 5) / 5
        : "none";
      const focusSignature = this.variant + "|" + (localBypass ? "local:zapret" : routeNodes.join(",")) + "|" + originKey;
      if (focusSignature === this.lastFocusSignature) return;
      this.lastFocusSignature = focusSignature;
      const routeVectors = routeLocations.map((location) => vector(location.lat, location.lon));
      let center;
      if (this.userLocation && routeVectors.length && this.variant !== "observatory") {
        // Give user location equal hemisphere weight so distant cities (e.g. Siberia) stay visible alongside multi-node EU routes.
        const routeCentroid = normalize(routeVectors.reduce(function (total, point) {
          return { x: total.x + point.x, y: total.y + point.y, z: total.z + point.z };
        }, { x: 0, y: 0, z: 0 }));
        const userVector = vector(this.userLocation.lat, this.userLocation.lon);
        center = normalize({ x: routeCentroid.x + userVector.x, y: routeCentroid.y + userVector.y, z: routeCentroid.z + userVector.z });
      } else {
        const vectors = locations.map((location) => vector(location.lat, location.lon));
        center = normalize(vectors.reduce(function (total, point) {
          return { x: total.x + point.x, y: total.y + point.y, z: total.z + point.z };
        }, { x: 0, y: 0, z: 0 }));
      }
      const vectors = locations.map((location) => vector(location.lat, location.lon));
      const maxAngle = Math.max.apply(Math, vectors.map((point) => Math.acos(clamp(dot(point, center), -1, 1))));
      const target = locationFromVector(center);
      this.targetLat = clamp(target.lat - (this.options.routeFocusLatitudeOffset || 0), -62, 72);
      this.targetLon = nearestLongitude(this.centerLon, target.lon);
      // Desktop opens on the selected segment; wheel zoom reveals the whole globe.
      // Other clients retain the established Android/site framing.
      if (Number.isFinite(this.options.routeFocusMinZoom)) {
        const singleNode = (routeNodes.length === 1 && !this.userLocation) || (localBypass && this.userLocation);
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
      this.markMapDirty();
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
      this.markMapDirty();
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
