using System.Text.RegularExpressions;
using UrbexT.Core.Models;

namespace UrbexT.Core.Catalogs;

public sealed record StatusInfo(string Id, string Label, string Glyph, string ColorHex);
public sealed record BuildingStateInfo(string Id, string Label, string ColorHex);
public sealed record ColorPresetInfo(string Hex, string Label);
public sealed record IconMetaInfo(string Id, string Label, string Glyph);
public sealed record SubtypePreset(string Label, string IconId);

public static class Catalogs
{
    public static readonly IReadOnlyList<StatusInfo> Statuses =
    [
        new("verified", "Подтверждён", "●", "#5B9D72"),
        new("unverified", "Требует проверки", "▲", "#D39239"),
        new("contested", "Спорный", "◆", "#B9A46B"),
        new("hazardous", "Опасен", "✖", "#C7564E"),
    ];

    public static readonly IReadOnlyDictionary<string, StatusInfo> StatusMap =
        Statuses.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyList<BuildingStateInfo> BuildingStates =
    [
        new("intact", "Целое / сохранное", "#6DB386"),
        new("good_preserved", "Хорошая сохранность", "#5B9D72"),
        new("mothballed", "На консервации", "#38BDF8"),
        new("active_guarded", "Действующее / эксплуатируется", "#E6EBE8"),
        new("reconstructed", "Реконструкция / ремонт", "#60A5FA"),
        new("unfinished", "Недострой / заморожено", "#A78BFA"),
        new("abandoned_solid", "Заброшено, каркас цел", "#84CC16"),
        new("stripped", "Разграблено / пустые коробки", "#B9A46B"),
        new("partially_damaged", "Частично разрушено", "#DF9E43"),
        new("dilapidated", "Ветхое / аварийное", "#F97316"),
        new("sealed", "Запечатано / заварено", "#94A3B8"),
        new("flooded", "Подтоплено / затоплено", "#14B8A6"),
        new("burned", "Выгоревшее (пожар)", "#FB7185"),
        new("ruined", "Разрушено / руины", "#DC6860"),
        new("collapsed", "Обрушение конструкций", "#C7564E"),
        new("under_demolition", "Снос / демонтаж", "#EC4899"),
    ];

    public static readonly IReadOnlyDictionary<string, BuildingStateInfo> BuildingStateMap =
        BuildingStates.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyDictionary<string, string> CategoryLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["industrial"] = "Промзона",
        ["bunker"] = "Спецобъект / Бункер",
        ["civilian"] = "Гражданский объект",
        ["infrastructure"] = "Инфраструктура",
        ["underground"] = "Подземка / Коллектор",
        ["military"] = "Военный объект / ВЧ",
        ["energy"] = "Энергетика / ТЭЦ",
        ["medical"] = "Медицина / Госпиталь",
        ["transport"] = "Транспорт / Депо / ЖД",
        ["hydro"] = "Гидротехника / Дамба",
        ["mining"] = "Шахта / Карьер",
        ["ruins"] = "Заброшка / Недострой",
    };

    public static readonly IReadOnlyDictionary<string, string> CategoryDefaultIcon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["industrial"] = "factory",
        ["bunker"] = "bunker",
        ["civilian"] = "building",
        ["infrastructure"] = "tower",
        ["underground"] = "tunnel",
        ["military"] = "military",
        ["energy"] = "power",
        ["medical"] = "hospital",
        ["transport"] = "train",
        ["hydro"] = "dam",
        ["mining"] = "shaft",
        ["ruins"] = "ruins",
    };

    public static readonly IReadOnlyDictionary<string, string> SecurityLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["none"] = "Нет охраны",
        ["low"] = "Слабая / обход",
        ["medium"] = "Средняя / ЧОП",
        ["high"] = "Строгий режим",
    };

    public static readonly IReadOnlyDictionary<string, string> EntryDifficultyLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["easy"] = "Свободный",
        ["moderate"] = "Средняя",
        ["hard"] = "Сложная",
        ["technical"] = "Спецснаряжение",
    };

    public static readonly IReadOnlyDictionary<string, string> RoleLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["scout"] = "Разведчик",
        ["cartographer"] = "Картограф",
        ["comms"] = "Связист Mesh",
        ["archivist"] = "Архивариус",
    };

    public static readonly IReadOnlyDictionary<string, string> BaseSectionLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["safety"] = "Безопасность",
        ["navigation"] = "Навигация",
        ["comms"] = "Связь / Mesh",
        ["architecture"] = "Конструкции",
        ["field_note"] = "Полевые заметки",
    };

    public static readonly IReadOnlyDictionary<string, string> ArchiveTypeLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["photo"] = "Фото",
        ["video"] = "Видео",
        ["audio"] = "Аудио",
        ["note"] = "Заметка",
        ["document"] = "Документ",
    };

    public static readonly IReadOnlyList<string> ZoneStyleOrder =
    [
        "solid", "dashed", "dense_dash", "dotted", "dash_dot", "morse",
        "long_dash", "double_line", "double_dashed", "bold", "glow",
        "neon_dash", "outline", "dashed_outline", "double_outline", "glow_outline"
    ];

    public static readonly IReadOnlyDictionary<string, string> ZoneStyleLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["solid"] = "Сплошная",
        ["dashed"] = "Пунктир",
        ["dense_dash"] = "Частый пунктир",
        ["dotted"] = "Точки",
        ["dash_dot"] = "Штрих-пунктир",
        ["morse"] = "Код Морзе",
        ["long_dash"] = "Длинный штрих",
        ["double_line"] = "Двойной контур",
        ["double_dashed"] = "Двойной пунктир",
        ["bold"] = "Жирный барьер",
        ["glow"] = "Свечение",
        ["neon_dash"] = "Неоновый штрих",
        ["outline"] = "Только контур",
        ["dashed_outline"] = "Пунктир без заливки",
        ["double_outline"] = "Двойной без заливки",
        ["glow_outline"] = "Свечение без заливки",
    };

    public static readonly IReadOnlyList<string> ZonePatternOrder =
    [
        "none", "no_fill", "hatch", "reverse_hatch", "cross_hatch", "grid",
        "dots", "dense_dots", "vertical", "horizontal", "brick", "hex_grid",
        "waves", "chevrons", "hazard_stripes"
    ];

    public static readonly IReadOnlyDictionary<string, string> ZonePatternLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["none"] = "Чистая заливка",
        ["no_fill"] = "Без заливки",
        ["hatch"] = "Штриховка ///",
        ["reverse_hatch"] = "Штриховка \\\\\\",
        ["cross_hatch"] = "Перекрёстная XXX",
        ["grid"] = "Сетка +++",
        ["dots"] = "Точки :::",
        ["dense_dots"] = "Частые точки",
        ["vertical"] = "Вертикаль |||",
        ["horizontal"] = "Горизонталь ===",
        ["brick"] = "Кладка / блоки",
        ["hex_grid"] = "Соты / гексы",
        ["waves"] = "Волны ~~~",
        ["chevrons"] = "Шеврон >>>",
        ["hazard_stripes"] = "Охранные полосы",
    };

    public static readonly IReadOnlyList<ColorPresetInfo> ZoneColorPresets =
    [
        new("#5B9D72", "Зелёный"),
        new("#DF9E43", "Янтарный"),
        new("#DC6860", "Красный"),
        new("#38BDF8", "Голубой"),
        new("#A78BFA", "Фиолетовый"),
        new("#E6EBE8", "Белый"),
        new("#F97316", "Оранжевый"),
        new("#14B8A6", "Бирюзовый"),
        new("#EC4899", "Маджента"),
        new("#84CC16", "Лайм"),
    ];

    public static readonly IReadOnlyList<IconMetaInfo> ObjectIcons =
    [
        new("factory", "Завод / цех", "⚙"),
        new("bunker", "Бункер / ЗС ГО", "⛨"),
        new("building", "Здание / корпус", "▣"),
        new("tower", "Вышка / мачта", "⟑"),
        new("tunnel", "Тоннель / метро", "∩"),
        new("warehouse", "Ангар / склад", "⌂"),
        new("power", "Подстанция / ЛЭП", "⚡"),
        new("boiler", "Котельная / ТЭЦ", "♨"),
        new("water", "Водоканал / коллектор", "≈"),
        new("fuel", "Склад ГСМ / цистерны", "🛢"),
        new("radar", "РЛС / радиоузел", "◎"),
        new("radiation", "Радиация / спецзона", "☢"),
        new("hazard", "Аварийный объект", "⚠"),
        new("skull", "Особая опасность", "☠"),
        new("observation", "Наблюдательный пункт", "◉"),
        new("gate", "КПП / периметр", "⊞"),
        new("crane", "Недострой / кран", "⌈"),
        new("hospital", "Госпиталь / санчасть", "✚"),
        new("airfield", "Аэродром / ВПП", "✈"),
        new("port", "Причал / док", "⚓"),
        new("shaft", "Шахта / карьер", "⚒"),
        new("workshop", "Депо / мастерская", "🔧"),
        new("camera", "Пост наблюдения", "◈"),
        new("pin", "Опорная точка", "⌖"),
        new("military", "Военный объект / ВЧ", "★"),
        new("silo", "ШПУ / ракетная шахта", "▲"),
        new("lab", "НИИ / лаборатория", "⚗"),
        new("biohazard", "Биоопасность / химзона", "☣"),
        new("antenna", "Ретранслятор / радио", "📡"),
        new("train", "Ж/Д узел / тупик", "▤"),
        new("bridge", "Мост / эстакада", "⌒"),
        new("dam", "Плотина / ГЭС / шлюз", "≡"),
        new("monument", "Усадьба / памятник / ДК", "🏛"),
        new("school", "Школа / корпус / ВУЗ", "▤"),
        new("hotel", "Санаторий / пансионат", "⌂"),
        new("ruins", "Руины / развалины", "▦"),
        new("shelter", "Убежище / бомбоубежище", "⛨"),
        new("fire", "Пожарная часть / МЧС", "▲"),
        new("compass", "Ориентир / триангуляция", "⌖"),
        new("stash", "Тайник / схрон / кэш", "◆"),
        new("substation", "Щитовая / ТП / РУ", "⚡"),
        new("cooling", "Градирня / ТЭЦ-труба", "⏢"),
        new("cistern", "Резервуар / РВС", "◯"),
        new("elevator", "Элеватор / зернобашня", "▮"),
        new("hangar", "Авиаангар / капонир", "⌂"),
        new("checkpoint", "Блокпост / шлагбаум", "⛔"),
        new("barracks", "Казарма / штаб ВЧ", "★"),
        new("range", "Полигон / стрельбище", "⊕"),
        new("searchlight", "Прожектор / ПВО-пост", "☀"),
        new("munition", "Арсенал / склад БК", "◆"),
        new("metro", "Станция / вестибюль метро", "Ⓜ"),
        new("vent", "Вентшахта / ВШ", "⊞"),
        new("drainage", "Штольня / дренаж", "≈"),
        new("catacomb", "Катакомбы / выработки", "∩"),
        new("vault", "Спецблок / хранилище", "⛨"),
        new("depot", "Ж/Д депо / веерное", "▤"),
        new("bridge_rail", "Ж/Д мост / виадук", "⌒"),
        new("pier", "Дебаркадер / пирс", "⚓"),
        new("lighthouse", "Маяк / створный знак", "✦"),
        new("quarry", "Карьер / разрез", "▽"),
        new("mine_cart", "Рудник / вагонетка", "⚒"),
        new("oil_rig", "Нефтекачка / скважина", "⟑"),
        new("pipeline", "Трубопровод / эстакада", "═"),
        new("morgue", "Морг / прозекторская", "✚"),
        new("sanatorium", "Профилакторий / лагерь", "⌂"),
        new("church", "Храм / колокольня", "✞"),
        new("castle", "Усадьба / замок / башня", "♖"),
        new("theater", "ДК / кинотеатр / клуб", "◈"),
        new("stadium", "Стадион / спортзал", "⬭"),
        new("mall", "ТЦ / универмаг / рынок", "▣"),
        new("generator", "ДГУ / резервный дизель", "⚡"),
        new("evac", "Точка эвакуации / выход", "↗"),
        new("water_tower", "Водонапорная башня", "⟑"),
        new("satellite_dish", "Спутниковая станция", "◎"),
        new("datacenter", "Серверная / ЦОД", "▤"),
        new("archive_vault", "Архив / спецфонд", "▣"),
        new("bus_depot", "Автопарк / АТП", "▤"),
        new("truck_yard", "Автобаза / рембокс", "⚙"),
        new("parking", "Паркинг / рампа", "Ⓟ"),
        new("signpost", "Развилка / указатель", "⤧"),
        new("perimeter", "Периметр / ограждение", "⊡"),
        new("transformer", "Трансформатор / ЩР", "⚡"),
        new("cold_storage", "Хладокомбинат / холод", "❄"),
        new("observatory", "Обсерватория / купол", "◠"),
        new("reactor", "Реактор / спецблок", "☢"),
        new("clinic", "Медпункт / амбулатория", "✚"),
        new("boiler_gauge", "Теплоузел / ИТП", "◔"),
        new("telemetry", "Пост КИПиА / телеметрия", "◈"),
        new("siren", "Сирена ГО / оповещение", "◉"),
        new("wifi_node", "Узел связи / Wi-Fi", "◎"),
        new("machinery", "Машзал / турбина", "⚙"),
        new("demolition", "Снос / демонтаж", "✖"),
        new("trail", "Тропа / скрытый лаз", "⇣"),
        new("vehicle_graveyard", "Отстойник техники", "⚙"),
        new("control_room", "Диспетчерская / АСУ", "▣"),
        new("alarm_post", "Тревожный пост / датчик", "⚠"),
    ];

    public static readonly IReadOnlyDictionary<string, IconMetaInfo> ObjectIconMap =
        ObjectIcons.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

    public static string NormalizeCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "industrial";
        var cleaned = raw.Trim().ToLowerInvariant();
        return CategoryLabels.ContainsKey(cleaned) ? cleaned : "industrial";
    }

    public static string? NormalizeIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Trim().ToLowerInvariant().Replace('-', '_');
        return ObjectIconMap.ContainsKey(cleaned) ? cleaned : null;
    }

    public static string? NormalizeBuildingState(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Trim().ToLowerInvariant().Replace('-', '_');
        return BuildingStateMap.ContainsKey(cleaned) ? cleaned : null;
    }

    public static string NormalizeStatus(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "unverified";
        var cleaned = raw.Trim().ToLowerInvariant();
        return StatusMap.ContainsKey(cleaned) ? cleaned : "unverified";
    }

    public static string NormalizeZoneStyle(string? raw)
    {
        var norm = (raw ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_');
        if (ZoneStyleLabels.ContainsKey(norm)) return norm;
        if (norm == "double") return "double_line";
        return "solid";
    }

    public static string NormalizeZonePattern(string? raw, bool legacyHatched = false)
    {
        var norm = (raw ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_');
        if (ZonePatternLabels.ContainsKey(norm)) return norm;
        return legacyHatched ? "hatch" : "none";
    }

    public static string? NormalizeZoneColor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        var prefixed = trimmed.StartsWith('#') ? trimmed : "#" + trimmed;
        return Regex.IsMatch(prefixed, "^#[0-9a-fA-F]{6}$") ? prefixed.ToUpperInvariant() : null;
    }

    public static string GetEffectiveIconId(UrbexObject obj)
    {
        return NormalizeIcon(obj.Icon)
            ?? (CategoryDefaultIcon.TryGetValue(obj.Category, out var fallback) ? fallback : "pin");
    }

    public static string GetEffectiveGlyph(UrbexObject obj)
    {
        var iconId = GetEffectiveIconId(obj);
        return ObjectIconMap.TryGetValue(iconId, out var meta) ? meta.Glyph : "⌖";
    }

    public static string GetEffectiveZoneColor(UrbexObject obj)
    {
        var explicitColor = NormalizeZoneColor(obj.ZoneColor);
        if (explicitColor is not null) return explicitColor;
        return StatusMap.TryGetValue(obj.Status, out var st) ? st.ColorHex : "#D39239";
    }

    public static bool IsOutlineOnlyZoneStyle(string? style) => style is "outline" or "dashed_outline" or "double_outline" or "glow_outline";

    public static IReadOnlyList<string> GetObjectPhotos(UrbexObject? obj)
    {
        if (obj is null) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        void Add(string? raw)
        {
            var trimmed = raw?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                list.Add(trimmed);
        }
        Add(obj.PhotoUrl);
        if (obj.Photos is not null)
        {
            foreach (var p in obj.Photos) Add(p);
        }
        return list;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} КБ";
        return $"{bytes / (1024.0 * 1024.0):F2} МБ";
    }
}
