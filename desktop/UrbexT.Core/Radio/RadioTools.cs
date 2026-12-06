using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UrbexT.Core.Models;

namespace UrbexT.Core.Radio;

public static class RadioTools
{
    public static readonly string[] Modulations = ["NFM", "FM", "PMR446", "LPD", "DMR", "LORA", "AM"];
    public static readonly string[] ToneModes = ["NONE", "CTCSS", "DCS", "DCS_INV"];
    public static readonly string[] PowerLevels = ["LOW", "MID", "HIGH"];
    public static readonly string[] EncryptionTypes = ["NONE", "SCRAMBLER", "ARC4", "AES128", "AES256"];

    public static List<RadioChannelPreset> CreateDefaultChannels(long nowMs) =>
    [
        new RadioChannelPreset
        {
            Id = "rch-pmr-1",
            Name = "PMR-1 · Разведка (основной)",
            RxFreqMhz = "446.00625",
            TxFreqMhz = "446.00625",
            Mode = "PMR446",
            BandwidthKhz = "12.5",
            ToneMode = "CTCSS",
            RxTone = "88.5",
            TxTone = "88.5",
            SquelchLevel = 3,
            PowerLevel = "LOW",
            EncryptionType = "NONE",
            EncryptionKey = string.Empty,
            TxInhibit = false,
            Notes = "Безлицензионный ближний канал группы, субтон 88.5 Hz.",
            UpdatedAt = nowMs,
        },
        new RadioChannelPreset
        {
            Id = "rch-lpd-tactical",
            Name = "LPD-23 · Периметр (DCS)",
            RxFreqMhz = "433.62500",
            TxFreqMhz = "433.62500",
            Mode = "LPD",
            BandwidthKhz = "12.5",
            ToneMode = "DCS",
            RxTone = "023",
            TxTone = "023",
            SquelchLevel = 4,
            PowerLevel = "MID",
            EncryptionType = "SCRAMBLER",
            EncryptionKey = "3300",
            TxInhibit = false,
            Notes = "Цифровой шумоподавитель D023N и инверсия спектра.",
            UpdatedAt = nowMs,
        },
        new RadioChannelPreset
        {
            Id = "rch-vhf-call",
            Name = "2м Вызывной / Репитер",
            RxFreqMhz = "145.50000",
            TxFreqMhz = "145.50000",
            Mode = "NFM",
            BandwidthKhz = "12.5",
            ToneMode = "CTCSS",
            RxTone = "NONE",
            TxTone = "103.5",
            SquelchLevel = 3,
            PowerLevel = "HIGH",
            EncryptionType = "NONE",
            EncryptionKey = string.Empty,
            TxInhibit = false,
            Notes = "Общий вызов 2м; приём открыт, передача с CTCSS 103.5 Hz.",
            UpdatedAt = nowMs,
        },
        new RadioChannelPreset
        {
            Id = "rch-lora-868",
            Name = "LoRa RU868 · Шифрканал",
            RxFreqMhz = "868.12500",
            TxFreqMhz = "868.12500",
            Mode = "LORA",
            BandwidthKhz = "125",
            ToneMode = "NONE",
            RxTone = "NONE",
            TxTone = "NONE",
            SquelchLevel = 0,
            PowerLevel = "LOW",
            EncryptionType = "AES256",
            EncryptionKey = "4a9f8c2e10b7d53a6f119c8e2b4d70a15e3c91f48b26a0d7c3e91f20b8a45c61",
            TxInhibit = false,
            Notes = "Цифровой канал Meshtastic LongFast RU868 с PSK AES-256.",
            UpdatedAt = nowMs,
        },
    ];

    public static string? NormalizeFrequencyMhz(string raw)
    {
        var cleaned = (raw ?? string.Empty).Trim().Replace(',', '.');
        if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            return null;
        if (!double.IsFinite(val) || val < 1.0 || val > 1300.0)
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"{val:F5}");
    }

    public static (string duplex, string offsetMhz) ComputeDuplexOffsetMhz(string rxFreq, string txFreq)
    {
        if (!double.TryParse(rxFreq.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var rx) ||
            !double.TryParse(txFreq.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var tx))
        {
            return (string.Empty, "0.00000");
        }
        var diff = tx - rx;
        if (Math.Abs(diff) < 0.00001) return (string.Empty, "0.00000");
        return (diff > 0 ? "+" : "-", string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(diff):F5}"));
    }

    public static string GenerateHexKey(int bytes)
    {
        var buf = RandomNumberGenerator.GetBytes(bytes);
        return Convert.ToHexString(buf).ToLowerInvariant();
    }

    public static string ExportChirpCsv(IReadOnlyList<RadioChannelPreset> channels)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Location,Name,Frequency,Duplex,Offset,Tone,rToneFreq,cToneFreq,DtcsCode,DtcsPolarity,Mode,TStep,Skip,Comment");
        for (var i = 0; i < channels.Count; i++)
        {
            var ch = channels[i];
            var (duplex, offset) = ComputeDuplexOffsetMhz(ch.RxFreqMhz, ch.TxFreqMhz);
            var tone = ch.ToneMode switch
            {
                "CTCSS" => ch.RxTone == "NONE" ? "Tone" : "TSQL",
                "DCS" or "DCS_INV" => "DTCS",
                _ => string.Empty
            };
            var safeName = ch.Name.Replace(",", " ");
            var safeNotes = (ch.Notes ?? string.Empty).Replace(",", " ");
            sb.AppendLine($"{i + 1},{safeName},{ch.RxFreqMhz},{duplex},{offset},{tone},{ch.TxTone},{ch.RxTone},023,NN,{ch.Mode},12.50,,{safeNotes}");
        }
        return sb.ToString();
    }
}
