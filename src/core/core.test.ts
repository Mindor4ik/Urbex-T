import test from 'node:test';
import assert from 'node:assert/strict';
import {
  bearingDeg,
  buildZoneCircle,
  computePolygonAreaM2,
  computePolygonPerimeterM,
  formatArea,
  formatCoordinates,
  formatDistance,
  getGpsSignalQuality,
  haversineDistanceM,
  isPointInPolygon,
  isValidCoordinate,
  latLonToPixel,
  pixelToLatLon,
  simplifyPolygonPoints,
} from './geo';
import {
  computePayloadChecksum,
  mergeUrbexDbPayloads,
  parseAndVerifyUrbexDb,
  serializeUrbexDb,
} from './urbexdb';
import { buildMeshMessage, normalizeNodeId } from './meshtastic';
import type { UrbexDbPayload } from './types';

function makeSamplePayload(): UrbexDbPayload {
  return {
    objects: [
      {
        id: 'obj-1',
        title: 'Градирня ТЭЦ-4',
        category: 'industrial',
        status: 'verified',
        lat: 55.7512,
        lon: 37.6184,
        elevationM: 142,
        description: 'Бетонная градирня',
        accessNotes: 'Южный периметр',
        hazards: ['Арматура'],
        createdAt: 1000,
        updatedAt: 2000,
        authorNodeId: '!a1b2c3d4',
      },
    ],
    meshMessages: [],
    baseArticles: [],
    archiveItems: [],
    profile: {
      id: 'local',
      callsign: 'Сокол-1',
      nodeId: '!a1b2c3d4',
      role: 'scout',
      emergencyContact: '',
      bio: '',
      updatedAt: 1000,
    },
    settings: {
      id: 'primary',
      powerProfile: 'balanced',
      gpsIntervalMs: 10000,
      coordinateFormat: 'dd',
      imageCacheLimitMb: 64,
      pageSize: 20,
      meshEnabled: false,
      mapLayer: 'satellite',
      autoSyncOnMesh: false,
      lowMemoryMode: false,
      offlineSectors: [],
      updatedAt: 1000,
    },
  };
}

test('geo: validates coordinates and formats DD, DMS, UTM', () => {
  assert.equal(isValidCoordinate(55.7512, 37.6184), true);
  assert.equal(isValidCoordinate(91, 37), false);
  assert.equal(isValidCoordinate(55, -181), false);

  const dd = formatCoordinates(55.7512, 37.6184, 'dd');
  assert.match(dd, /55\.75120° N, 37\.61840° E/);

  const dms = formatCoordinates(55.7512, 37.6184, 'dms');
  assert.match(dms, /55°45'/);

  const utm = formatCoordinates(55.7512, 37.6184, 'utm');
  assert.match(utm, /37U/);

  const masked = formatCoordinates(55.7512, 37.6184, 'dd', true);
  assert.equal(masked, '••.•••••° · ••.•••••° [OPSEC]');
});

test('geo: haversine distance, bearing, and pixel projection roundtrip', () => {
  const dist = haversineDistanceM(55.7512, 37.6184, 55.7602, 37.6184);
  assert.ok(dist > 990 && dist < 1010, `Expected ~1000m, got ${dist}`);
  assert.equal(formatDistance(850), '850 м');
  assert.equal(formatDistance(1540), '1.54 км');

  const brg = bearingDeg(55.7512, 37.6184, 55.7602, 37.6184);
  assert.ok(brg < 1 || brg > 359);

  const proj = {
    centerLat: 55.7512,
    centerLon: 37.6184,
    metersPerPixel: 5,
    width: 800,
    height: 600,
  };
  const px = latLonToPixel(55.755, 37.622, proj);
  const back = pixelToLatLon(px.x, px.y, proj);
  assert.ok(Math.abs(back.lat - 55.755) < 0.0001);
  assert.ok(Math.abs(back.lon - 37.622) < 0.0001);
});

test('geo: slippy tile coordinates roundtrip accurately', async () => {
  const { lonToTileX, latToTileY, tileXToLon, tileYToLat } = await import('./geo');
  const z = 14;
  const tx = lonToTileX(37.6184, z);
  const ty = latToTileY(55.7512, z);
  assert.ok(Math.abs(tileXToLon(tx, z) - 37.6184) < 0.0001);
  assert.ok(Math.abs(tileYToLat(ty, z) - 55.7512) < 0.0001);
});

test('urbexdb: serializes, verifies checksum, and auto-normalizes modified or cross-version payloads', () => {
  const payload = makeSamplePayload();
  const serialized = serializeUrbexDb(payload, '!a1b2c3d4', 5000);
  const parsed = parseAndVerifyUrbexDb(serialized);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.warnings.length, 0);
    assert.equal(parsed.bundle.manifest.checksum, computePayloadChecksum(payload));
    assert.equal(parsed.bundle.payload.objects.length, 1);
  }

  // Simulate another build or externally edited title with old manifest checksum
  const crossVersion = serialized.replace('Градирня ТЭЦ-4', 'Подменённый объект');
  const recovered = parseAndVerifyUrbexDb(crossVersion);
  assert.equal(recovered.ok, true);
  if (recovered.ok) {
    assert.equal(recovered.bundle.payload.objects[0].title, 'Подменённый объект');
    assert.ok(recovered.warnings.length >= 1);
    assert.match(recovered.bundle.manifest.checksum, /^uxdb-/);
    assert.notEqual(recovered.bundle.manifest.checksum, computePayloadChecksum(payload));
  }
});

test('urbexdb: resolves merge conflicts across strategies', () => {
  const current = makeSamplePayload();
  const incoming = makeSamplePayload();
  incoming.objects[0] = {
    ...incoming.objects[0],
    title: 'Обновлённая градирня',
    updatedAt: 5000,
  };
  incoming.objects.push({
    ...incoming.objects[0],
    id: 'obj-2',
    title: 'Новый бункер',
    updatedAt: 3000,
  });

  const keepNewer = mergeUrbexDbPayloads(current, incoming, 'keep_newer');
  assert.equal(keepNewer.stats.added, 1);
  assert.equal(keepNewer.stats.updated, 1);
  assert.equal(keepNewer.payload.objects.find((o) => o.id === 'obj-1')?.title, 'Обновлённая градирня');

  const skipExisting = mergeUrbexDbPayloads(current, incoming, 'skip_existing');
  assert.equal(skipExisting.stats.added, 1);
  assert.equal(skipExisting.stats.skipped, 1);
  assert.equal(skipExisting.payload.objects.find((o) => o.id === 'obj-1')?.title, 'Градирня ТЭЦ-4');
});

test('meshtastic: normalizes node IDs and frames SOS packets', () => {
  assert.equal(normalizeNodeId('a1b2'), '!a1b20000');
  const pkt = buildMeshMessage({
    channelId: 'ch-sos',
    senderNodeId: '!a1b2c3d4',
    senderCallsign: 'Сокол-1',
    kind: 'sos',
    body: 'Травма голеностопа, сектор Б',
    hopLimit: 5,
    lat: 55.7512,
    lon: 37.6184,
    timestamp: 1700000000000,
  });

  assert.equal(pkt.kind, 'sos');
  assert.ok(pkt.frameHex.startsWith('94c30305'));
  assert.equal(pkt.lat, 55.7512);
});

test('geo: classifies GPS signal accuracy into green, yellow, and red levels', () => {
  const good = getGpsSignalQuality(12);
  assert.equal(good.level, 'good');
  assert.equal(good.colorHex, '#6DB386');

  const edgeGood = getGpsSignalQuality(15);
  assert.equal(edgeGood.level, 'good');

  const moderate = getGpsSignalQuality(28);
  assert.equal(moderate.level, 'moderate');
  assert.equal(moderate.colorHex, '#DF9E43');

  const poorDist = getGpsSignalQuality(72);
  assert.equal(poorDist.level, 'poor');
  assert.equal(poorDist.colorHex, '#DC6860');

  const poorErr = getGpsSignalQuality(10, true);
  assert.equal(poorErr.level, 'poor');

  const poorNull = getGpsSignalQuality(null);
  assert.equal(poorNull.level, 'poor');
});

test('geo: computes polygon zone area, perimeter, hit-testing, circle, and simplification', () => {
  const circle = buildZoneCircle(55.7512, 37.6184, 100, 16);
  assert.equal(circle.length, 16);

  const area = computePolygonAreaM2(circle);
  // 100m radius 16-gon area ~ 30,614 m2 (close to pi*100^2 = 31,416)
  assert.ok(area > 29_000 && area < 32_500, `Expected ~30614 m2, got ${area}`);
  assert.match(formatArea(area), /га/);
  assert.equal(formatArea(450), '450 м²');

  const perimeter = computePolygonPerimeterM(circle);
  assert.ok(perimeter > 600 && perimeter < 640, `Expected ~624m, got ${perimeter}`);

  assert.equal(isPointInPolygon(55.7512, 37.6184, circle), true);
  assert.equal(isPointInPolygon(55.7600, 37.6184, circle), false);

  const densePath = [
    { lat: 55.751200, lon: 37.618400 },
    { lat: 55.751210, lon: 37.618410 }, // ~1.3m apart -> pruned
    { lat: 55.751400, lon: 37.618400 }, // ~22m apart -> kept
    { lat: 55.751400, lon: 37.618800 }, // ~25m apart -> kept
  ];
  const simplified = simplifyPolygonPoints(densePath, 8);
  assert.equal(simplified.length, 3);
});

test('urbexdb: preserves PDA mode, orientation, and mapLoadAnimationEnabled across export and import', () => {
  const payload = makeSamplePayload();
  payload.settings.pdaModeEnabled = true;
  payload.settings.pdaOrientation = 'landscape';
  payload.settings.mapLoadAnimationEnabled = false;
  payload.settings.updatedAt = 8000;

  const serialized = serializeUrbexDb(payload, '!a1b2c3d4', 9000);
  const parsed = parseAndVerifyUrbexDb(serialized);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.bundle.payload.settings.pdaModeEnabled, true);
    assert.equal(parsed.bundle.payload.settings.pdaOrientation, 'landscape');
    assert.equal(parsed.bundle.payload.settings.mapLoadAnimationEnabled, false);
  }

  const current = makeSamplePayload();
  const merged = mergeUrbexDbPayloads(current, payload, 'keep_newer');
  assert.equal(merged.payload.settings.pdaModeEnabled, true);
  assert.equal(merged.payload.settings.pdaOrientation, 'landscape');
  assert.equal(merged.payload.settings.mapLoadAnimationEnabled, false);
});

test('urbexdb: parses manual code template and normalizes Android photoUri compatibility', async () => {
  const { buildUrbexDbTemplateJson } = await import('./urbexdb');
  const templateRaw = buildUrbexDbTemplateJson();
  const res = parseAndVerifyUrbexDb(templateRaw);
  assert.equal(res.ok, true);
  if (res.ok) {
    assert.equal(res.bundle.payload.objects.length, 1);
    assert.equal(res.bundle.payload.objects[0].title, 'ТЭЦ-1 · Заброшенный мазутный корпус');
    assert.match(res.bundle.manifest.checksum, /^uxdb-/);
    assert.ok(res.warnings.length >= 1);
  }

  const minimalManual = JSON.stringify({
    manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
    payload: {
      objects: [
        {
          id: 'tmn-1',
          title: 'Водонапорная башня (Тюмень)',
          lat: 57.15,
          lon: 65.53,
          photoUri: 'https://example.com/tower.jpg',
          zoneColor: '38bdf8',
          zoneStyle: 'DASHED',
          zoneHatched: true,
        },
      ],
    },
  });
  const parsedMinimal = parseAndVerifyUrbexDb(minimalManual);
  assert.equal(parsedMinimal.ok, true);
  if (parsedMinimal.ok) {
    assert.equal(parsedMinimal.bundle.payload.objects[0].photoUrl, 'https://example.com/tower.jpg');
    assert.equal(parsedMinimal.bundle.payload.objects[0].category, 'industrial');
    assert.equal(parsedMinimal.bundle.payload.objects[0].zoneColor, '#38BDF8');
    assert.equal(parsedMinimal.bundle.payload.objects[0].zoneStyle, 'dashed');
    assert.equal(parsedMinimal.bundle.payload.objects[0].zoneHatched, true);
    assert.equal(parsedMinimal.bundle.payload.settings.editorEnabled, false);
  }
});

test('labels: normalizes zone colors, 16 zone styles, 15 zone patterns, and legacy zoneHatched compatibility', async () => {
  const {
    ZONE_COLOR_PRESETS,
    ZONE_PATTERN_LABELS,
    ZONE_PATTERN_ORDER,
    ZONE_STYLE_LABELS,
    ZONE_STYLE_ORDER,
    getEffectiveZoneColor,
    getEffectiveZonePattern,
    getObjectPhotos,
    isOutlineOnlyZoneStyle,
    normalizeZoneColor,
    normalizeZonePattern,
    normalizeZoneStyle,
  } = await import('./labels');

  assert.equal(ZONE_STYLE_ORDER.length, 16);
  for (const st of ZONE_STYLE_ORDER) {
    assert.ok(ZONE_STYLE_LABELS[st]?.length > 0);
    assert.equal(normalizeZoneStyle(st.toUpperCase()), st);
  }
  assert.equal(normalizeZoneStyle('dash-dot'), 'dash_dot');
  assert.equal(normalizeZoneStyle('LONG-DASH'), 'long_dash');
  assert.equal(normalizeZoneStyle('double'), 'double_line');
  assert.equal(normalizeZoneStyle('dashed-outline'), 'dashed_outline');
  assert.equal(normalizeZoneStyle('double-dashed'), 'double_dashed');
  assert.equal(normalizeZoneStyle('glow-outline'), 'glow_outline');
  assert.equal(normalizeZoneStyle('DOTTED'), 'dotted');
  assert.equal(normalizeZoneStyle('unknown'), 'solid');
  assert.equal(isOutlineOnlyZoneStyle('outline'), true);
  assert.equal(isOutlineOnlyZoneStyle('dashed_outline'), true);
  assert.equal(isOutlineOnlyZoneStyle('double_outline'), true);
  assert.equal(isOutlineOnlyZoneStyle('glow_outline'), true);
  assert.equal(isOutlineOnlyZoneStyle('double_dashed'), false);

  assert.equal(ZONE_PATTERN_ORDER.length, 15);
  for (const pat of ZONE_PATTERN_ORDER) {
    assert.ok(ZONE_PATTERN_LABELS[pat]?.length > 0);
    assert.equal(normalizeZonePattern(pat.toUpperCase()), pat);
  }
  assert.equal(normalizeZonePattern('no-fill'), 'no_fill');
  assert.equal(ZONE_PATTERN_LABELS.no_fill, 'Без заливки');
  assert.equal(normalizeZonePattern('cross-hatch'), 'cross_hatch');
  assert.equal(normalizeZonePattern('hazard-stripes'), 'hazard_stripes');
  assert.equal(normalizeZonePattern('hex-grid'), 'hex_grid');
  assert.equal(normalizeZonePattern('reverse-hatch'), 'reverse_hatch');
  assert.equal(normalizeZonePattern(undefined, true), 'hatch');
  assert.equal(normalizeZonePattern(undefined, false), 'none');
  assert.equal(getEffectiveZonePattern({ zonePattern: undefined, zoneHatched: true }), 'hatch');
  assert.equal(getEffectiveZonePattern({ zonePattern: 'no_fill', zoneHatched: true }), 'no_fill');
  assert.equal(getEffectiveZonePattern({ zonePattern: 'grid', zoneHatched: false }), 'grid');

  assert.equal(ZONE_COLOR_PRESETS.length, 10);
  assert.equal(normalizeZoneColor('38bdf8'), '#38BDF8');
  assert.equal(normalizeZoneColor(' #a78bfa '), '#A78BFA');
  assert.equal(normalizeZoneColor('invalid'), undefined);

  assert.equal(getEffectiveZoneColor({ status: 'hazardous', zoneColor: undefined }), '#C7564E');
  assert.equal(getEffectiveZoneColor({ status: 'hazardous', zoneColor: '#38BDF8' }), '#38BDF8');

  assert.deepEqual(
    getObjectPhotos({
      photoUrl: 'https://example.com/a.jpg',
      photos: ['https://example.com/b.jpg', 'https://example.com/a.jpg', '  '],
    }),
    ['https://example.com/a.jpg', 'https://example.com/b.jpg']
  );
  assert.deepEqual(
    getObjectPhotos({
      photoUrl: 'https://example.com/cover.jpg',
      photos: ['https://example.com/cover.jpg', 'https://example.com/extra.jpg'],
    }),
    ['https://example.com/cover.jpg', 'https://example.com/extra.jpg']
  );
});

test('urbexdb: roundtrips expanded zoneStyle and zonePattern including legacy zoneHatched fallback', () => {
  const manual = JSON.stringify({
    manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
    payload: {
      objects: [
        {
          id: 'z-1',
          title: 'Сектор с двойным контуром',
          lat: 55.75,
          lon: 37.62,
          zoneStyle: 'double-line',
          zonePattern: 'cross-hatch',
        },
        {
          id: 'z-2',
          title: 'Сектор со старым флагом штриховки',
          lat: 55.76,
          lon: 37.63,
          zoneStyle: 'glow',
          zoneHatched: true,
        },
      ],
    },
  });
  const parsed = parseAndVerifyUrbexDb(manual);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.bundle.payload.objects[0].zoneStyle, 'double_line');
    assert.equal(parsed.bundle.payload.objects[0].zonePattern, 'cross_hatch');
    assert.equal(parsed.bundle.payload.objects[0].zoneHatched, true);

    assert.equal(parsed.bundle.payload.objects[1].zoneStyle, 'glow');
    assert.equal(parsed.bundle.payload.objects[1].zonePattern, 'hatch');
    assert.equal(parsed.bundle.payload.objects[1].zoneHatched, true);
  }
});

test('urbexdb: preserves multiple photos across photos, photoUrls, and photoUrl', () => {
  const manual = JSON.stringify({
    manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
    payload: {
      objects: [
        {
          id: 'multi-1',
          title: 'ТЭЦ-2 (multi)',
          lat: 55.7,
          lon: 37.6,
          photoUrl: 'https://example.com/1.jpg',
          photoUrls: ['https://example.com/2.jpg', 'https://example.com/1.jpg'],
          photos: ['https://example.com/3.jpg'],
        },
      ],
    },
  });
  const parsed = parseAndVerifyUrbexDb(manual);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    const obj = parsed.bundle.payload.objects[0];
    assert.equal(obj.photoUrl, 'https://example.com/1.jpg');
    assert.deepEqual(obj.photos, [
      'https://example.com/1.jpg',
      'https://example.com/3.jpg',
      'https://example.com/2.jpg',
    ]);
  }
});

test('urbexdb: strips comments outside strings while preserving URLs and parses annotated template', async () => {
  const { buildUrbexDbTemplateJson, stripJsonComments } = await import('./urbexdb');

  const input = `/* header comment */\n{\n  // inline comment\n  "url": "https://example.com/a//b/*keep*/",\n  "note": "line \\"quoted\\" // keep"\n}`;
  const cleaned = stripJsonComments(input);
  const parsedJson = JSON.parse(cleaned) as { url: string; note: string };
  assert.equal(parsedJson.url, 'https://example.com/a//b/*keep*/');
  assert.equal(parsedJson.note, 'line "quoted" // keep');

  const plainTemplate = buildUrbexDbTemplateJson(false);
  const plainJson = JSON.parse(plainTemplate) as { manifest: { checksum: string } };
  assert.equal(plainJson.manifest.checksum, 'manual');

  const hintedTemplate = buildUrbexDbTemplateJson(true);
  assert.match(hintedTemplate, /ПРАВИЛА СОЗДАНИЯ БАЗЫ ДАННЫХ/);
  assert.match(hintedTemplate, /Дополнительные таблицы:/);
  assert.match(hintedTemplate, /\/\/ Уникальный ID объекта/);

  const parsedTemplate = parseAndVerifyUrbexDb(hintedTemplate);
  assert.equal(parsedTemplate.ok, true);
  if (parsedTemplate.ok) {
    assert.equal(parsedTemplate.bundle.payload.objects.length, 1);
    assert.equal(parsedTemplate.bundle.payload.baseArticles.length, 1);
    assert.equal(parsedTemplate.bundle.payload.objects[0].photoUrl, 'https://example.com/photo.jpg');
  }
});

test('radio: normalizes frequencies, computes duplex offsets, generates keys, and builds CHIRP CSV', async () => {
  const {
    buildChirpCsv,
    computeDuplexOffsetMhz,
    createDefaultRadioChannels,
    generateRadioCryptoKey,
    normalizeFrequencyMhz,
  } = await import('./radio');

  assert.equal(normalizeFrequencyMhz('446,00625'), '446.00625');
  assert.equal(normalizeFrequencyMhz('145.5'), '145.50000');
  assert.equal(normalizeFrequencyMhz('0.2'), null);
  assert.equal(normalizeFrequencyMhz('9999'), null);

  assert.deepEqual(computeDuplexOffsetMhz('145.60000', '145.00000'), {
    duplex: '-',
    offsetMhz: '0.60000',
  });
  assert.deepEqual(computeDuplexOffsetMhz('433.625', '433.625'), {
    duplex: '',
    offsetMhz: '0.00000',
  });

  const aes256 = generateRadioCryptoKey('AES256');
  assert.equal(aes256.length, 64);
  assert.match(aes256, /^[0-9a-f]{64}$/);
  assert.equal(generateRadioCryptoKey('AES128').length, 32);
  assert.equal(generateRadioCryptoKey('ARC4').length, 10);
  assert.equal(generateRadioCryptoKey('NONE'), '');

  const defaults = createDefaultRadioChannels(1000);
  assert.ok(defaults.length >= 4);
  const csv = buildChirpCsv(defaults);
  const lines = csv.split('\n');
  assert.equal(lines.length, defaults.length + 1);
  assert.match(lines[0], /^Location,Name,Frequency,Duplex,Offset,Tone/);
  assert.match(csv, /446\.00625.*TSQL,88\.5,88\.5/);
  assert.match(csv, /433\.62500.*DTCS,.*023,NN/);
  assert.match(csv, /\[AES256\]/);
});

test('cloudSync: sanitizes secrets before export and encrypts/decrypts payload with AES-256-GCM', async () => {
  const {
    DEFAULT_CLOUD_SYNC_CONFIG,
    decodeRemoteSnapshot,
    decryptSyncContent,
    encodeOutgoingSnapshot,
    encryptSyncContent,
    isEncryptedSyncEnvelope,
    sanitizePayloadForSync,
  } = await import('./cloudSync');

  const payload = makeSamplePayload();
  payload.settings.cloudSync = {
    ...DEFAULT_CLOUD_SYNC_CONFIG,
    enabled: true,
    provider: 'github_gist',
    authToken: 'ghp_super_secret_token',
    username: 'scout-op',
    encryptionPassphrase: 'my-strong-passphrase',
    gistId: 'gist-12345',
  };

  const sanitized = sanitizePayloadForSync(payload);
  assert.equal(sanitized.settings.cloudSync?.authToken, '');
  assert.equal(sanitized.settings.cloudSync?.username, '');
  assert.equal(sanitized.settings.cloudSync?.encryptionPassphrase, '');
  // Original remains intact
  assert.equal(payload.settings.cloudSync?.authToken, 'ghp_super_secret_token');

  const cipherText = await encryptSyncContent('{"hello":"urbex"}', 'secret-field-pass');
  assert.equal(isEncryptedSyncEnvelope(cipherText), true);
  const decrypted = await decryptSyncContent(cipherText, 'secret-field-pass');
  assert.equal(decrypted, '{"hello":"urbex"}');

  await assert.rejects(
    () => decryptSyncContent(cipherText, 'wrong-pass'),
    /Неверный пароль/
  );

  // Full snapshot encode -> decode roundtrip
  const outgoing = await encodeOutgoingSnapshot(
    payload,
    '!a1b2c3d4',
    payload.settings.cloudSync
  );
  assert.equal(isEncryptedSyncEnvelope(outgoing), true);
  assert.equal(outgoing.includes('ghp_super_secret_token'), false);

  const restored = await decodeRemoteSnapshot(outgoing, 'my-strong-passphrase');
  assert.equal(restored.payload.objects.length, 1);
  assert.equal(restored.payload.settings.cloudSync?.authToken, '');

  // Merging remote snapshot retains local secrets
  const merged = mergeUrbexDbPayloads(payload, restored.payload, 'keep_newer');
  assert.equal(merged.payload.settings.cloudSync?.authToken, 'ghp_super_secret_token');
  assert.equal(merged.payload.settings.cloudSync?.encryptionPassphrase, 'my-strong-passphrase');
});

test('navigation: tracks deduplicated tab history, pops back to real previous tab, and validates IDs', async () => {
  const {
    isValidModuleId,
    isValidSettingsCategory,
    popTabHistory,
    pushTabHistory,
  } = await import('./navigation');

  assert.equal(isValidModuleId('objects'), true);
  assert.equal(isValidModuleId('invalid'), false);
  assert.equal(isValidSettingsCategory('radio_mesh'), true);
  assert.equal(isValidSettingsCategory('about'), true);
  assert.equal(isValidSettingsCategory('unknown'), false);

  let hist = pushTabHistory(['map'], 'objects');
  hist = pushTabHistory(hist, 'objects'); // deduplicate repeated same tab
  hist = pushTabHistory(hist, 'menu');
  hist = pushTabHistory(hist, 'settings');
  assert.deepEqual(hist, ['map', 'objects', 'menu', 'settings']);

  const step1 = popTabHistory(hist);
  assert.equal(step1.previous, 'menu');
  assert.deepEqual(step1.remaining, ['map', 'objects', 'menu']);

  const step2 = popTabHistory(step1.remaining);
  assert.equal(step2.previous, 'objects');
  assert.deepEqual(step2.remaining, ['map', 'objects']);

  const stepRoot = popTabHistory(['map']);
  assert.equal(stepRoot.previous, null);
  assert.deepEqual(stepRoot.remaining, ['map']);
});

test('navigation & urbexdb: resolves independent Mesh/Frequencies tabs and roundtrips radioChannelsTabEnabled', async () => {
  const {
    isCommsModuleVisible,
    resolveCommsSubTab,
    sanitizeActiveModule,
  } = await import('./navigation');

  assert.equal(isCommsModuleVisible(false, false), false);
  assert.equal(isCommsModuleVisible(false, true), true);
  assert.equal(isCommsModuleVisible(true, false), true);

  assert.equal(resolveCommsSubTab('packets', false, true), 'radio');
  assert.equal(resolveCommsSubTab('radio', true, false), 'packets');
  assert.equal(resolveCommsSubTab('radio', true, true), 'radio');

  assert.equal(
    sanitizeActiveModule('mesh', { pdaModeEnabled: true, meshEnabled: false, radioChannelsTabEnabled: true }),
    'mesh'
  );
  assert.equal(
    sanitizeActiveModule('mesh', { pdaModeEnabled: true, meshEnabled: false, radioChannelsTabEnabled: false }),
    'map'
  );
  assert.equal(
    sanitizeActiveModule('apps', { pdaModeEnabled: false, meshEnabled: true, radioChannelsTabEnabled: true }),
    'map'
  );

  const { createSeedPayload } = await import('../data/seed');
  const seedPayload = createSeedPayload();
  assert.equal(seedPayload.settings.meshEnabled, false);
  assert.equal(seedPayload.settings.radioChannelsTabEnabled, false);
  assert.equal(
    isCommsModuleVisible(
      seedPayload.settings.meshEnabled,
      Boolean(seedPayload.settings.radioChannelsTabEnabled)
    ),
    false
  );

  const payload = makeSamplePayload();
  payload.settings.meshEnabled = true;
  payload.settings.radioChannelsTabEnabled = false;
  const serialized = serializeUrbexDb(payload, '!a1b2c3d4', 12000);
  const parsed = parseAndVerifyUrbexDb(serialized);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.bundle.payload.settings.meshEnabled, true);
    assert.equal(parsed.bundle.payload.settings.radioChannelsTabEnabled, false);
  }
});

test('geo: offsetCoordinate moves coordinates accurately and translateZone shifts polygon perimeter', async () => {
  const { offsetCoordinate, translateZone } = await import('./geo');
  const origin = { lat: 55.7512, lon: 37.6184 };
  const movedNorth = offsetCoordinate(origin.lat, origin.lon, 100, 0);
  const movedEast = offsetCoordinate(origin.lat, origin.lon, 0, 100);

  const distN = haversineDistanceM(origin.lat, origin.lon, movedNorth.lat, movedNorth.lon);
  const distE = haversineDistanceM(origin.lat, origin.lon, movedEast.lat, movedEast.lon);
  assert.ok(distN > 98 && distN < 102, `Expected ~100m N, got ${distN}`);
  assert.ok(distE > 98 && distE < 102, `Expected ~100m E, got ${distE}`);
  assert.ok(movedNorth.lat > origin.lat);
  assert.ok(movedEast.lon > origin.lon);

  const zone = buildZoneCircle(origin.lat, origin.lon, 50, 8);
  const dLat = movedNorth.lat - origin.lat;
  const dLon = movedEast.lon - origin.lon;
  const shiftedZone = translateZone(zone, dLat, dLon);
  assert.ok(shiftedZone && shiftedZone.length === zone.length);
  assert.equal(isPointInPolygon(origin.lat + dLat, origin.lon + dLon, shiftedZone), true);
  assert.equal(translateZone(undefined, dLat, dLon), undefined);
});

test('labels & urbexdb: normalizes 96 object icons, 12 structure categories, subtype presets, and roundtrips .urbexdb', async () => {
  const {
    CATEGORY_LABELS,
    CATEGORY_DEFAULT_ICON,
    CATEGORY_SUBTYPES,
    OBJECT_ICONS,
    OBJECT_ICON_META,
    getEffectiveObjectIcon,
    normalizeObjectCategory,
    normalizeObjectIcon,
    normalizeObjectSubtype,
  } = await import('./labels');

  assert.equal(OBJECT_ICONS.length, 96);
  for (const id of OBJECT_ICONS) {
    assert.ok(OBJECT_ICON_META[id]?.label.length > 0);
  }
  const categoryKeys = Object.keys(CATEGORY_LABELS) as Array<keyof typeof CATEGORY_LABELS>;
  assert.equal(categoryKeys.length, 12);
  for (const cat of categoryKeys) {
    assert.ok(CATEGORY_LABELS[cat].length > 0);
    assert.ok(OBJECT_ICON_META[CATEGORY_DEFAULT_ICON[cat]]?.label.length > 0);
    assert.ok(CATEGORY_SUBTYPES[cat].length >= 5);
    for (const preset of CATEGORY_SUBTYPES[cat]) {
      assert.ok(preset.label.trim().length > 0);
      assert.ok(OBJECT_ICON_META[preset.icon]?.label.length > 0);
    }
  }

  assert.equal(normalizeObjectCategory('  MILITARY '), 'military');
  assert.equal(normalizeObjectCategory('unknown_cat'), 'industrial');
  assert.equal(normalizeObjectIcon('  RADIATION '), 'radiation');
  assert.equal(normalizeObjectIcon('  SILO '), 'silo');
  assert.equal(normalizeObjectIcon('  WATER-TOWER '), 'water_tower');
  assert.equal(normalizeObjectIcon('  SIREN '), 'siren');
  assert.equal(normalizeObjectIcon('  ALARM-POST '), 'alarm_post');
  assert.equal(normalizeObjectIcon('  SUB-STATION '), undefined);
  assert.equal(normalizeObjectIcon('bridge-rail'), 'bridge_rail');
  assert.equal(normalizeObjectIcon('  CATACOMB '), 'catacomb');
  assert.equal(normalizeObjectIcon('unknown-icon'), undefined);
  assert.equal(normalizeObjectSubtype('  Бомбоубежище ЗС ГО  '), 'Бомбоубежище ЗС ГО');
  assert.equal(normalizeObjectSubtype('   '), undefined);
  assert.equal(getEffectiveObjectIcon({ category: 'bunker', icon: undefined }), 'bunker');
  assert.equal(getEffectiveObjectIcon({ category: 'underground', icon: undefined }), 'tunnel');
  assert.equal(getEffectiveObjectIcon({ category: 'military', icon: undefined }), 'military');
  assert.equal(getEffectiveObjectIcon({ category: 'hydro', icon: undefined }), 'dam');
  assert.equal(getEffectiveObjectIcon({ category: 'industrial', icon: 'radar' }), 'radar');
  assert.equal(getEffectiveObjectIcon({ category: 'energy', icon: 'substation' }), 'substation');

  const manualJson = JSON.stringify({
    manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
    payload: {
      objects: [
        {
          id: 'icon-test-1',
          title: 'ТП-110 кВ Сектор-9',
          category: 'ENERGY',
          subtype: '  Подстанция / ОРУ / ТП  ',
          icon: 'SUBSTATION',
          lat: 55.75,
          lon: 37.62,
        },
        {
          id: 'icon-test-2',
          title: 'Неизвестная категория и иконка',
          category: 'weird_type',
          subtype: '   ',
          icon: 'not_valid',
          lat: 55.76,
          lon: 37.63,
        },
      ],
    },
  });
  const parsed = parseAndVerifyUrbexDb(manualJson);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.bundle.payload.objects[0].category, 'energy');
    assert.equal(parsed.bundle.payload.objects[0].subtype, 'Подстанция / ОРУ / ТП');
    assert.equal(parsed.bundle.payload.objects[0].icon, 'substation');
    assert.equal(parsed.bundle.payload.objects[1].category, 'industrial');
    assert.equal(parsed.bundle.payload.objects[1].subtype, undefined);
    assert.equal(parsed.bundle.payload.objects[1].icon, undefined);
    assert.equal(getEffectiveObjectIcon(parsed.bundle.payload.objects[1]), 'factory');
  }
});

test('geo: hides map object labels when zoomed out while respecting setting', async () => {
  const {
    MAP_LABEL_MIN_TILE_ZOOM,
    MAP_LABEL_MIN_ZOOM_IDX,
    shouldShowMapObjectLabels,
    shouldShowMapObjectLabelsByZoomIdx,
  } = await import('./geo');

  assert.equal(shouldShowMapObjectLabels(true, MAP_LABEL_MIN_TILE_ZOOM), true);
  assert.equal(shouldShowMapObjectLabels(undefined, 14.0), true);
  assert.equal(shouldShowMapObjectLabels(true, 13.0), false);
  assert.equal(shouldShowMapObjectLabels(false, 16.0), false);

  assert.equal(shouldShowMapObjectLabelsByZoomIdx(true, MAP_LABEL_MIN_ZOOM_IDX), true);
  assert.equal(shouldShowMapObjectLabelsByZoomIdx(undefined, 4), true);
  assert.equal(shouldShowMapObjectLabelsByZoomIdx(true, 2), false);
  assert.equal(shouldShowMapObjectLabelsByZoomIdx(true, 0), false);
  assert.equal(shouldShowMapObjectLabelsByZoomIdx(false, 5), false);
});

test('motion: computes bounded staggered tile delays without scroll lag for long lists', async () => {
  const {
    TILE_ENTER_CASCADE_LIMIT,
    TILE_ENTER_DURATION_SEC,
    TILE_ENTER_STEP_SEC,
    computeTileDelaySec,
    tileEnterMotion,
  } = await import('./motion');

  assert.equal(computeTileDelaySec(-3), 0);
  assert.equal(computeTileDelaySec(0), 0);
  assert.equal(computeTileDelaySec(1), TILE_ENTER_STEP_SEC);
  assert.equal(computeTileDelaySec(4), Number((4 * TILE_ENTER_STEP_SEC).toFixed(4)));
  // Items past cascade limit (e.g., scrolled/paginated items) appear immediately with 0 delay
  assert.equal(computeTileDelaySec(TILE_ENTER_CASCADE_LIMIT), 0);
  assert.equal(computeTileDelaySec(42), 0);

  const first = tileEnterMotion(0);
  assert.equal(first.initial.opacity, 0);
  assert.equal(first.initial.y, 12);
  assert.equal(first.animate.opacity, 1);
  assert.equal(first.animate.y, 0);
  assert.equal(first.transition.duration, TILE_ENTER_DURATION_SEC);
  assert.equal(first.transition.delay, 0);

  const later = tileEnterMotion(15);
  assert.equal(later.transition.delay, 0);
  assert.ok(later.transition.duration < TILE_ENTER_DURATION_SEC);
  assert.equal(later.initial.y, 6);
});

test('map zoneRenderUtils: filters hidden/invalid zones, resolves draft colors, and avoids redundant canvas resizes', async () => {
  const {
    computeCanvasBufferMetrics,
    resolveDraftZoneColorHex,
    resolveVisibleSavedZones,
  } = await import('../features/map/zoneRenderUtils');

  const sample = makeSamplePayload().objects[0];
  const withZone = {
    ...sample,
    id: 'obj-z1',
    zone: [
      { lat: 55.75, lon: 37.61 },
      { lat: 55.751, lon: 37.61 },
      { lat: 55.751, lon: 37.612 },
    ],
  };
  const withTinyZone = {
    ...sample,
    id: 'obj-z2',
    zone: [
      { lat: 55.75, lon: 37.61 },
      { lat: 55.751, lon: 37.61 },
    ],
  };
  const objects = [sample, withZone, withTinyZone];

  assert.deepEqual(
    resolveVisibleSavedZones(objects, { hiddenObjectId: null, showObjectZones: true }).map((o) => o.id),
    ['obj-z1']
  );
  assert.deepEqual(
    resolveVisibleSavedZones(objects, { hiddenObjectId: 'obj-z1', showObjectZones: true }),
    []
  );
  assert.deepEqual(
    resolveVisibleSavedZones(objects, { hiddenObjectId: null, showObjectZones: false }),
    []
  );

  assert.equal(resolveDraftZoneColorHex('', 'hazardous'), '#C7564E');
  assert.equal(resolveDraftZoneColorHex('38bdf8', 'hazardous'), '#38BDF8');

  // Matching backing store dimensions must NOT resize (prevents canvas clear flicker)
  assert.deepEqual(computeCanvasBufferMetrics(2240, 1440, 1120, 720, 2), {
    targetWidth: 2240,
    targetHeight: 1440,
    needsResize: false,
  });
  // DPR clamped to 2 and detects resize when viewport changes
  assert.deepEqual(computeCanvasBufferMetrics(2240, 1440, 390, 844, 3), {
    targetWidth: 780,
    targetHeight: 1688,
    needsResize: true,
  });
});

test('labels & urbexdb: normalizes 16 BuildingState statuses and roundtrips .urbexdb safely', async () => {
  const {
    BUILDING_STATE_META,
    BUILDING_STATE_ORDER,
    normalizeBuildingState,
  } = await import('./labels');

  assert.equal(BUILDING_STATE_ORDER.length, 16);
  for (const state of BUILDING_STATE_ORDER) {
    assert.ok(BUILDING_STATE_META[state]?.label.length > 0);
    assert.match(BUILDING_STATE_META[state].colorHex, /^#[0-9A-F]{6}$/i);
    assert.equal(normalizeBuildingState(state.toUpperCase()), state);
  }
  assert.equal(normalizeBuildingState('mothballed'), 'mothballed');
  assert.equal(normalizeBuildingState('partially-damaged'), 'partially_damaged');
  assert.equal(normalizeBuildingState('  UNDER-DEMOLITION '), 'under_demolition');
  assert.equal(normalizeBuildingState(''), undefined);
  assert.equal(normalizeBuildingState('unknown-state'), undefined);

  const manualJson = JSON.stringify({
    manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
    payload: {
      objects: [
        {
          id: 'bs-1',
          title: 'Корпус на консервации',
          lat: 55.75,
          lon: 37.62,
          buildingState: 'MOTHBALLED',
        },
        {
          id: 'bs-2',
          title: 'Аварийный цех (дефис)',
          lat: 55.76,
          lon: 37.63,
          buildingState: 'abandoned-solid',
        },
        {
          id: 'bs-3',
          title: 'Старый объект без статуса здания',
          lat: 55.77,
          lon: 37.64,
        },
      ],
    },
  });

  const parsed = parseAndVerifyUrbexDb(manualJson);
  assert.equal(parsed.ok, true);
  if (parsed.ok) {
    assert.equal(parsed.bundle.payload.objects[0].buildingState, 'mothballed');
    assert.equal(parsed.bundle.payload.objects[1].buildingState, 'abandoned_solid');
    assert.equal(parsed.bundle.payload.objects[2].buildingState, undefined);
  }

  const payload = makeSamplePayload();
  payload.objects[0].buildingState = 'collapsed';
  const serialized = serializeUrbexDb(payload, '!a1b2c3d4', 15000);
  const roundtrip = parseAndVerifyUrbexDb(serialized);
  assert.equal(roundtrip.ok, true);
  if (roundtrip.ok) {
    assert.equal(roundtrip.bundle.payload.objects[0].buildingState, 'collapsed');
  }
});

test('urbexdb: imports real Android Тюменьv2.urbexdb export and legacy cross-version payloads without checksum errors', async () => {
  const fs = await import('node:fs');
  const path = await import('node:path');
  const fixturePath = path.resolve(process.cwd(), 'public/assets/aistudio/______v2.urbexdb__1__85cb52bd.json');
  const rawFixture = fs.readFileSync(fixturePath, 'utf-8');

  const res = parseAndVerifyUrbexDb(rawFixture);
  assert.equal(res.ok, true);
  if (res.ok) {
    assert.equal(res.warnings.length, 0);
    assert.equal(res.bundle.payload.objects.length, 10);
    assert.equal(res.bundle.payload.baseArticles.length, 2);
    const first = res.bundle.payload.objects[0];
    assert.equal(first.category, 'civilian');
    assert.equal(first.status, 'verified');
    assert.equal(first.securityLevel, 'medium');
    assert.equal(first.entryDifficulty, 'hard');
    assert.equal(first.zonePattern, 'no_fill');
    assert.equal(first.zoneHatched, false);
    assert.equal(first.photoUrl, undefined);
    assert.equal(first.zoneColor, undefined);
    assert.equal(res.bundle.payload.baseArticles[0].section, 'safety');
    assert.equal(res.bundle.payload.settings.mapLayer, 'satellite');
    assert.equal(res.bundle.payload.settings.defaultObjectsView, 'cards');
    assert.equal(res.bundle.payload.settings.mapLoadAnimationEnabled, true);
    assert.equal(res.bundle.payload.settings.sidebarCollapseEnabled, true);
  }

  // Older/other-version database with outdated checksum, v2.1.0 manifest, nulls, and omitted tables
  const legacyOtherVersion = JSON.stringify({
    manifest: {
      format: 'urbex-t-db',
      version: '2.1.0',
      checksum: 'uxdb-00000000deadbeef',
      counts: { objects: 99 },
    },
    payload: {
      objects: [
        {
          id: 'old-1',
          title: 'Старый бункер',
          category: 'BUNKER',
          status: 'HAZARDOUS',
          lat: 57.15,
          lon: 65.52,
          photoUri: null,
          zoneColor: null,
          floorsOrDepth: null,
          buildingState: null,
          zonePattern: 'NO_FILL',
          zoneHatched: true,
        },
      ],
    },
  });
  const legacyRes = parseAndVerifyUrbexDb(legacyOtherVersion);
  assert.equal(legacyRes.ok, true);
  if (legacyRes.ok) {
    assert.equal(legacyRes.bundle.payload.objects.length, 1);
    assert.equal(legacyRes.bundle.payload.objects[0].zonePattern, 'no_fill');
    assert.equal(legacyRes.bundle.payload.objects[0].zoneHatched, false);
    assert.equal(legacyRes.bundle.payload.objects[0].buildingState, undefined);
    assert.equal(legacyRes.bundle.manifest.counts.objects, 1);
    assert.match(legacyRes.bundle.manifest.checksum, /^uxdb-/);
    assert.ok(legacyRes.warnings.length >= 2);
  }
});

test('urbexdb: normalizes legacy desktop powerProfile aliases (low_power -> eco, high_accuracy -> precision)', () => {
  const mk = (powerProfile: string) =>
    JSON.stringify({
      manifest: { format: 'urbex-t-db', version: '1.0.0', checksum: 'manual' },
      payload: {
        objects: [],
        settings: { powerProfile },
      },
    });

  const low = parseAndVerifyUrbexDb(mk('low_power'));
  assert.equal(low.ok, true);
  if (low.ok) assert.equal(low.bundle.payload.settings.powerProfile, 'eco');

  const high = parseAndVerifyUrbexDb(mk('high_accuracy'));
  assert.equal(high.ok, true);
  if (high.ok) assert.equal(high.bundle.payload.settings.powerProfile, 'precision');

  const manual = parseAndVerifyUrbexDb(mk('MANUAL'));
  assert.equal(manual.ok, true);
  if (manual.ok) assert.equal(manual.bundle.payload.settings.powerProfile, 'manual');
});
