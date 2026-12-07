using UrbexT.Core.Models;
using UrbexT.Core.Radio;

namespace UrbexT.Core.Data;

public static class SeedData
{
    public const double DefaultCenterLat = 55.751244;
    public const double DefaultCenterLon = 37.618423;

    public static UrbexDbPayload CreateSeedPayload(long? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return new UrbexDbPayload
        {
            Profile = new UserProfile
            {
                Id = "local",
                Callsign = "Сокол-1",
                NodeId = "!a48f20c1",
                Role = "scout",
                EmergencyContact = "Канал Recon-1 / +7 (900) 000-11-22",
                Bio = "Автономный полевой узел ПК. Основная специализация: промзоны, подземные коллекторы и картография секторов.",
                UpdatedAt = now - 86_400_000,
            },
            Settings = new AppSettings
            {
                Id = "primary",
                PowerProfile = "balanced",
                GpsIntervalMs = 10_000,
                CoordinateFormat = "dd",
                ImageCacheLimitMb = 128,
                PageSize = 16,
                MeshEnabled = false,
                RadioChannelsTabEnabled = true,
                MapLayer = "satellite",
                AutoSyncOnMesh = false,
                LowMemoryMode = false,
                ShowObjectZones = true,
                ShowObjectLabels = true,
                ShowMapGrid = true,
                ShowCompassHud = true,
                MapLoadAnimationEnabled = true,
                DefaultObjectsView = "cards",
                AutoCenterGps = false,
                KeepScreenAwake = false,
                DefaultZoneRadiusM = 80,
                HazardProximityAlertM = 150,
                ConfirmBeforeDelete = true,
                HapticFeedback = true,
                MaskCoordinatesOnScreen = false,
                PdaModeEnabled = false,
                PdaOrientation = "landscape",
                EditorEnabled = false,
                RadioChannels = RadioTools.CreateDefaultChannels(now - 3_600_000),
                CloudSync = new CloudSyncConfig(),
                OfflineSectors =
                [
                    new OfflineMapSector
                    {
                        Id = "sec-central",
                        Name = "Сектор Центр (вектор + сетка)",
                        CenterLat = DefaultCenterLat,
                        CenterLon = DefaultCenterLon,
                        RadiusKm = 6,
                        ZoomMin = 11,
                        ZoomMax = 17,
                        SizeMb = 14.2,
                        CachedAt = now - 172_800_000,
                    },
                    new OfflineMapSector
                    {
                        Id = "sec-north",
                        Name = "Промзона Север-3",
                        CenterLat = 55.764,
                        CenterLon = 37.631,
                        RadiusKm = 4,
                        ZoomMin = 12,
                        ZoomMax = 17,
                        SizeMb = 8.6,
                        CachedAt = now - 64_800_000,
                    },
                ],
                UiScalePercent = 100,
                SidebarCollapseEnabled = true,
                UpdatedAt = now - 3_600_000,
            },
            Objects =
            [
                new UrbexObject
                {
                    Id = "obj-cooling-tower",
                    Title = "Градирня ТЭЦ-4 (блок Б)",
                    Category = "industrial",
                    Subtype = "Градирня / дымовая труба",
                    Icon = "cooling",
                    Status = "verified",
                    BuildingState = "good_preserved",
                    Lat = 55.7554,
                    Lon = 37.6248,
                    ElevationM = 148,
                    Description = "Четыре железобетонные башенные градирни постройки 1974 года. Внешняя лестница сохранна до отметки +32 м, внутренняя чаша сухая.",
                    AccessNotes = "Подход с восточной насыпи вдоль старой ж/д ветки. Западный КПП под наблюдением.",
                    Hazards = ["Осыпающийся бетон свода", "Открытые приямки в насосной"],
                    SecurityLevel = "low",
                    EntryDifficulty = "moderate",
                    FloorsOrDepth = "+32 м (внешняя лестница)",
                    CustomParams =
                    [
                        new ObjectParam { Key = "Год постройки", Value = "1974" },
                        new ObjectParam { Key = "Конструкция", Value = "Железобетон" },
                    ],
                    Zone =
                    [
                        new GeoPoint { Lat = 55.7560, Lon = 37.6238 },
                        new GeoPoint { Lat = 55.7561, Lon = 37.6261 },
                        new GeoPoint { Lat = 55.7547, Lon = 37.6260 },
                        new GeoPoint { Lat = 55.7548, Lon = 37.6237 },
                    ],
                    ZoneStyle = "dash_dot",
                    ZonePattern = "grid",
                    ZoneHatched = true,
                    CreatedAt = now - 432_000_000,
                    UpdatedAt = now - 86_400_000,
                    AuthorNodeId = "!94f1c208",
                },
                new UrbexObject
                {
                    Id = "obj-bunker-west",
                    Title = "Защитный узел связи В-12",
                    Category = "bunker",
                    Subtype = "Бомбоубежище ЗС ГО",
                    Icon = "bunker",
                    Status = "unverified",
                    BuildingState = "flooded",
                    Lat = 55.7476,
                    Lon = 37.6104,
                    ElevationM = 126,
                    Description = "Заглублённый бетонный оголовок с двойной гермодверью ГД-1. По предварительным данным, нижний ярус подтоплен на 20–30 см.",
                    AccessNotes = "Вентиляционная шахта в 45 м к северу от портала. Требуется проверка газоанализатором.",
                    Hazards = ["Застойный воздух / низкий O2", "Ржавые скобы спуска"],
                    SecurityLevel = "none",
                    EntryDifficulty = "hard",
                    FloorsOrDepth = "-14 м (2 яруса)",
                    CustomParams =
                    [
                        new ObjectParam { Key = "Затопление", Value = "20–30 см" },
                        new ObjectParam { Key = "Гермодверь", Value = "ГД-1" },
                    ],
                    CreatedAt = now - 259_200_000,
                    UpdatedAt = now - 43_200_000,
                    AuthorNodeId = "!a48f20c1",
                },
                new UrbexObject
                {
                    Id = "obj-sanatorium",
                    Title = "Санаторий «Лесной», западное крыло",
                    Category = "civilian",
                    Subtype = "Санаторий / пионерлагерь",
                    Icon = "sanatorium",
                    Status = "contested",
                    BuildingState = "dilapidated",
                    Lat = 55.7582,
                    Lon = 37.6092,
                    ElevationM = 159,
                    Description = "Кирпичный корпус 1958 года с арочной галереей второго этажа. В части помещений зафиксированы следы недавнего демонтажа рам.",
                    AccessNotes = "Сведения о режиме охраны противоречивы: два отчёта за прошлый месяц расходятся по активности патруля.",
                    Hazards = ["Ветхие деревянные перекрытия чердака", "Битое стекло"],
                    SecurityLevel = "low",
                    EntryDifficulty = "easy",
                    FloorsOrDepth = "3 этажа + чердак",
                    CustomParams = [new ObjectParam { Key = "Год постройки", Value = "1958" }],
                    CreatedAt = now - 604_800_000,
                    UpdatedAt = now - 129_600_000,
                    AuthorNodeId = "!3c08a91e",
                },
                new UrbexObject
                {
                    Id = "obj-substation",
                    Title = "Щитовой зал подстанции 110 кВ",
                    Category = "infrastructure",
                    Subtype = "Подстанция / ОРУ / ТП",
                    Icon = "substation",
                    Status = "hazardous",
                    BuildingState = "mothballed",
                    Lat = 55.7468,
                    Lon = 37.6289,
                    ElevationM = 138,
                    Description = "Выведенный из эксплуатации главный щит управления с аналоговой телеметрией. Северная галерея примыкает к действующему ОРУ.",
                    AccessNotes = "Вход строго запрещён со стороны действующих ячеек. Посещение только при подтверждённом снятии напряжения.",
                    Hazards = ["Близость действующей ЛЭП", "Масляные следы в кабельном канале"],
                    SecurityLevel = "high",
                    EntryDifficulty = "technical",
                    FloorsOrDepth = "1 этаж + кабельный полуэтаж",
                    CustomParams = [new ObjectParam { Key = "Напряжение рядом", Value = "110 кВ ОРУ" }],
                    Zone =
                    [
                        new GeoPoint { Lat = 55.7473, Lon = 37.6281 },
                        new GeoPoint { Lat = 55.7474, Lon = 37.6298 },
                        new GeoPoint { Lat = 55.7463, Lon = 37.6297 },
                        new GeoPoint { Lat = 55.7464, Lon = 37.6280 },
                    ],
                    ZoneColor = "#DC6860",
                    ZoneStyle = "glow",
                    ZonePattern = "hazard_stripes",
                    ZoneHatched = true,
                    CreatedAt = now - 518_400_000,
                    UpdatedAt = now - 21_600_000,
                    AuthorNodeId = "!94f1c208",
                },
            ],
            MeshMessages = [],
            BaseArticles =
            [
                new BaseArticle
                {
                    Id = "base-gas-safety",
                    Title = "Контроль воздушной среды в подземных узлах",
                    Section = "safety",
                    Summary = "Пороги O2/CO/H2S, правила спуска в коллекторы и признаки застойных зон.",
                    Content = "1. Перед спуском в замкнутые объёмы (оголовки, дренажные камеры, кабельные тоннели) обязательна выдержка люка открытым не менее 15 минут.\n2. Критические пороги:\n   - Кислород (O2): норма 20.9%, нижний предел допуска 19.5%.\n   - Угарный газ (CO): порог тревоги 35 ppm.\n   - Сероводород (H2S): порог 10 ppm (притупляет обоняние при высокой концентрации).\n3. Если газоанализатор отсутствует, запрещено спускаться ниже первого яруса при наличии запаха затхлости или видимой дымки у пола.",
                    UpdatedAt = now - 864_000_000,
                    Pinned = true,
                },
                new BaseArticle
                {
                    Id = "base-structural-check",
                    Title = "Оценка несущих конструкций на объектах 1950–1980 гг.",
                    Section = "safety",
                    Summary = "Признаки аварийного перекрытия, коррозия арматуры и безопасные траектории.",
                    Content = "1. Деревянные перекрытия старых санаториев и казарм: двигайтесь вдоль капитальных стен и несущих балок, избегайте центра пролётов со следами протечек.\n2. Сборный железобетон: продольные трещины на нижней грани плит ПК и оголённая ржавая арматура указывают на потерю преднапряжения.\n3. Металлоконструкции градирен и эстакад: проверяйте опорные косынки и болтовые узлы.",
                    UpdatedAt = now - 691_200_000,
                    Pinned = false,
                },
                new BaseArticle
                {
                    Id = "base-datums-coords",
                    Title = "Системы координат: DD, DMS и UTM в полевых условиях",
                    Section = "navigation",
                    Summary = "Быстрый перевод форматов, привязка к сетке и минимизация ошибки дрейфа GPS.",
                    Content = "1. WGS-84 (DD — десятичные градусы): стандарт для цифровых треков и обмена пакетами.\n2. DMS (градусы/минуты/секунды): удобно для голосового диктанта по рации.\n3. UTM: метрическая сетка, позволяющая отмерять дистанцию в метрах напрямую по карте.",
                    UpdatedAt = now - 518_400_000,
                    Pinned = false,
                },
            ],
            ArchiveItems = [],
        };
    }
}
