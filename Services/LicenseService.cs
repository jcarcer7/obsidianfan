using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ObsidianFan.Services;

public sealed class LocalLicenseRecord
{
    public string LicenseKeyMasked { get; set; } = string.Empty;
    public string BuyerEmail { get; set; } = string.Empty;
    public string MachineFingerprint { get; set; } = string.Empty;
    public DateTime ActivatedAtUtc { get; set; }
    public string SignatureHex { get; set; } = string.Empty;
}

public sealed class LicenseActivationResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public int UsesCount { get; init; }
}

public enum TrialState
{
    Active = 0,
    Expired = 1,
    /// <summary>All stored trial seals were altered or belong to another machine.</summary>
    Tampered = 2
}

public sealed class TrialInfo
{
    public TrialState State { get; init; }
    public int DaysRemaining { get; init; }
    public DateTime StartedAtUtc { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
    public bool IsActive => State == TrialState.Active;
}

/// <summary>Hardware-bound, HMAC-signed trial seal. Mirrored in 3 locations (file, HKCU, HKLM).</summary>
public sealed class TrialRecord
{
    public string MachineFingerprint { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public bool ExpiryPromptShown { get; set; }
    public string SignatureHex { get; set; } = string.Empty;
}

/// <summary>
/// Validates ObsidianFan Pro license keys against the official Gumroad Licenses API
/// (max 2 devices per key) and stores a hardware-bound, HMAC-signed + DPAPI-encrypted
/// offline activation token so copying the file to another PC will NOT unlock Pro.
/// </summary>
public static class LicenseService
{
    // === CONFIGURACION DE GUMROAD (1 LINEA): ===
    // Cuando publiques tu producto en Gumroad, pega aqui tu "Product ID"
    // (lo ves en Gumroad -> Product -> Content -> License key -> "product_id").
    public const string GumroadProductId = "e0zlw6aEgxI6lVqrPWO7rw==";

    public const int MaxActivationsPerKey = 2;
    private const string GumroadVerifyEndpoint = "https://api.gumroad.com/v2/licenses/verify";
    private const string HmacSalt = "ObsidianFanPro::v3::HWBind::94C_Failsafe_2026";

    private static readonly string LicenseFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ObsidianFan",
        "license.dat");

    private static bool? _cachedProUnlocked;
    private static LocalLicenseRecord? _cachedRecord;

    public static bool IsGumroadConfigured =>
        !string.IsNullOrWhiteSpace(GumroadProductId) &&
        !GumroadProductId.StartsWith("PEGA_AQUI", StringComparison.OrdinalIgnoreCase);

    public static bool IsActivatedPro
    {
        get
        {
            if (_cachedProUnlocked.HasValue)
                return _cachedProUnlocked.Value;

            RefreshLocalLicenseStatus();
            return _cachedProUnlocked ?? false;
        }
    }

    public static LocalLicenseRecord? CurrentLicense
    {
        get
        {
            if (_cachedProUnlocked == null)
                RefreshLocalLicenseStatus();
            return _cachedRecord;
        }
    }

    public static void RefreshLocalLicenseStatus()
    {
        _cachedProUnlocked = false;
        _cachedRecord = null;

        try
        {
            if (!File.Exists(LicenseFilePath))
                return;

            byte[] protectedBytes = File.ReadAllBytes(LicenseFilePath);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, GetEntropyBytes(), DataProtectionScope.CurrentUser);
            string json = Encoding.UTF8.GetString(plainBytes);

            var rec = JsonSerializer.Deserialize<LocalLicenseRecord>(json);
            if (rec == null || string.IsNullOrWhiteSpace(rec.MachineFingerprint) || string.IsNullOrWhiteSpace(rec.SignatureHex))
                return;

            string currentHw = GetMachineFingerprint();
            if (!string.Equals(rec.MachineFingerprint, currentHw, StringComparison.Ordinal))
                return;

            string expectedSig = ComputeSignature(rec.LicenseKeyMasked, rec.BuyerEmail, rec.MachineFingerprint, rec.ActivatedAtUtc);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(rec.SignatureHex),
                    Encoding.ASCII.GetBytes(expectedSig)))
                return;

            _cachedRecord = rec;
            _cachedProUnlocked = true;
        }
        catch
        {
            // Corrupted or copied from another machine -> silently stay in Community mode
            _cachedProUnlocked = false;
            _cachedRecord = null;
        }
    }

    // =====================================================================
    // 14-DAY FULL PRO TRIAL (Community edition)
    // - Starts automatically on first launch, no account / no card / no e-mail.
    // - After expiry the app keeps working for free as Community (sensors, fans, Watchdog).
    // - Seal is HMAC-signed + bound to this machine and mirrored in 3 places
    //   (DPAPI file, HKCU, HKLM) so deleting one copy does not restart the trial.
    // - Clock rollback is detected through a persisted "last seen" timestamp.
    // NOTE: this is friction-level protection for honest users, not DRM (the project is GPL-3.0).
    // =====================================================================
    public const int TrialDays = 14;
    private const string TrialRegValue = "TrialSeal";
    private const int TrialHeartbeatMinutes = 30;

    private static readonly object TrialLock = new();
    private static TrialRecord? _trial;
    private static bool _trialLoaded;
    private static bool _trialTampered;
    private static bool _tamperPromptShownThisSession;
    private static DateTime _processMaxUtc = DateTime.MinValue;

    private static string _trialFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ObsidianFan",
        "trial.dat");
    private static string _trialRegPathUser = @"Software\ObsidianFan";
    private static string _trialRegPathMachine = @"SOFTWARE\ObsidianFan";

    /// <summary>Test hook: replace the clock.</summary>
    internal static Func<DateTime> UtcNowProvider = () => DateTime.UtcNow;

    /// <summary>Test hook: redirect trial storage to an isolated sandbox (never touches real seals).</summary>
    internal static void UseIsolatedTrialStorageForTests(string tag)
    {
        _trialFilePath = Path.Combine(Path.GetTempPath(), $"ObsidianFanTrialTest_{tag}", "trial.dat");
        _trialRegPathUser = $@"Software\ObsidianFanTest_{tag}";
        _trialRegPathMachine = $@"SOFTWARE\ObsidianFanTest_{tag}";
        ResetTrialCacheForTests();
    }

    internal static void ResetTrialCacheForTests()
    {
        lock (TrialLock)
        {
            _trial = null;
            _trialLoaded = false;
            _trialTampered = false;
            _tamperPromptShownThisSession = false;
            _processMaxUtc = DateTime.MinValue;
        }
    }

    internal static void WipeIsolatedTrialStorageForTests(bool wipeFile, bool wipeHkcu, bool wipeHklm)
    {
        try { if (wipeFile && File.Exists(_trialFilePath)) File.Delete(_trialFilePath); } catch { }
        try { if (wipeHkcu) Registry.CurrentUser.DeleteSubKeyTree(_trialRegPathUser, false); } catch { }
        try { if (wipeHklm) Registry.LocalMachine.DeleteSubKeyTree(_trialRegPathMachine, false); } catch { }
    }

    internal static void CorruptIsolatedTrialStorageForTests()
    {
        try { if (File.Exists(_trialFilePath)) File.WriteAllBytes(_trialFilePath, new byte[] { 1, 2, 3, 4 }); } catch { }
        try { using var k = Registry.CurrentUser.CreateSubKey(_trialRegPathUser); k.SetValue(TrialRegValue, "{\"tampered\":true}"); } catch { }
        try { using var k = Registry.LocalMachine.CreateSubKey(_trialRegPathMachine); k.SetValue(TrialRegValue, "{\"tampered\":true}"); } catch { }
    }

    public static TrialInfo GetTrialInfo()
    {
        lock (TrialLock)
        {
            EnsureTrialLoaded();
            return EvaluateTrial();
        }
    }

    public static bool IsTrialActive => GetTrialInfo().IsActive;

    /// <summary>True once per expired trial (and once per session for tampered seals).</summary>
    public static bool ShouldShowTrialEndedPrompt
    {
        get
        {
            if (IsActivatedPro) return false;
            lock (TrialLock)
            {
                EnsureTrialLoaded();
                var info = EvaluateTrial();
                if (info.State == TrialState.Active) return false;
                if (_trialTampered || _trial == null) return !_tamperPromptShownThisSession;
                return !_trial.ExpiryPromptShown;
            }
        }
    }

    public static void MarkTrialEndedPromptShown()
    {
        lock (TrialLock)
        {
            EnsureTrialLoaded();
            _tamperPromptShownThisSession = true;
            if (_trial == null) return;
            _trial.ExpiryPromptShown = true;
            PersistTrial(_trial);
        }
    }

    private static void EnsureTrialLoaded()
    {
        if (_trialLoaded) return;
        _trialLoaded = true;
        _trialTampered = false;
        _trial = null;

        var file = TryReadTrialFile();
        var user = TryReadTrialRegistry(Registry.CurrentUser, _trialRegPathUser);
        var machine = TryReadTrialRegistry(Registry.LocalMachine, _trialRegPathMachine);

        var valid = new[] { file.Rec, user.Rec, machine.Rec }.Where(r => r != null).Select(r => r!).ToList();
        bool anyTracePresent = file.Present || user.Present || machine.Present;

        if (valid.Count == 0)
        {
            if (anyTracePresent)
            {
                // Seals exist but none is valid for this machine -> altered / copied -> no free trial.
                _trialTampered = true;
                return;
            }

            // True first launch on this machine: start the 14-day Pro trial.
            DateTime now = UtcNowProvider();
            _trial = new TrialRecord { StartedAtUtc = now, LastSeenUtc = now, ExpiryPromptShown = false };
            PersistTrial(_trial);
            return;
        }

        // Merge surviving copies: earliest start, latest sighting, prompt flag if any copy says so.
        _trial = new TrialRecord
        {
            StartedAtUtc = valid.Min(r => r.StartedAtUtc),
            LastSeenUtc = valid.Max(r => r.LastSeenUtc),
            ExpiryPromptShown = valid.Any(r => r.ExpiryPromptShown)
        };
        PersistTrial(_trial); // heals any deleted/corrupted copy
    }

    private static TrialInfo EvaluateTrial()
    {
        if (_trialTampered || _trial == null)
        {
            return new TrialInfo { State = TrialState.Tampered, DaysRemaining = 0 };
        }

        DateTime now = UtcNowProvider();
        if (now > _processMaxUtc) _processMaxUtc = now;

        // Never trust a clock that went backwards: use the highest time ever witnessed.
        DateTime effectiveNow = now;
        if (_trial.LastSeenUtc > effectiveNow) effectiveNow = _trial.LastSeenUtc;
        if (_processMaxUtc > effectiveNow) effectiveNow = _processMaxUtc;

        // Heartbeat: persist the highest sighting at most every 30 minutes.
        if (effectiveNow > _trial.LastSeenUtc.AddMinutes(TrialHeartbeatMinutes))
        {
            _trial.LastSeenUtc = effectiveNow;
            PersistTrial(_trial);
        }

        DateTime expires = _trial.StartedAtUtc.AddDays(TrialDays);
        if (effectiveNow >= expires)
        {
            return new TrialInfo
            {
                State = TrialState.Expired,
                DaysRemaining = 0,
                StartedAtUtc = _trial.StartedAtUtc,
                ExpiresAtUtc = expires
            };
        }

        int days = (int)Math.Ceiling((expires - effectiveNow).TotalDays);
        return new TrialInfo
        {
            State = TrialState.Active,
            DaysRemaining = Math.Clamp(days, 1, TrialDays),
            StartedAtUtc = _trial.StartedAtUtc,
            ExpiresAtUtc = expires
        };
    }

    private static (bool Present, TrialRecord? Rec) TryReadTrialFile()
    {
        try
        {
            if (!File.Exists(_trialFilePath)) return (false, null);
            byte[] prot = File.ReadAllBytes(_trialFilePath);
            byte[] plain = ProtectedData.Unprotect(prot, GetEntropyBytes(), DataProtectionScope.CurrentUser);
            return (true, ValidateTrialJson(Encoding.UTF8.GetString(plain)));
        }
        catch
        {
            return (true, null);
        }
    }

    private static (bool Present, TrialRecord? Rec) TryReadTrialRegistry(RegistryKey root, string path)
    {
        try
        {
            using var k = root.OpenSubKey(path);
            string? json = k?.GetValue(TrialRegValue) as string;
            if (string.IsNullOrEmpty(json)) return (false, null);
            return (true, ValidateTrialJson(json));
        }
        catch
        {
            return (false, null);
        }
    }

    private static TrialRecord? ValidateTrialJson(string json)
    {
        try
        {
            var rec = JsonSerializer.Deserialize<TrialRecord>(json);
            if (rec == null || string.IsNullOrWhiteSpace(rec.SignatureHex)) return null;
            if (!string.Equals(rec.MachineFingerprint, GetMachineFingerprint(), StringComparison.Ordinal)) return null;

            string expected = ComputeTrialSignature(rec);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(rec.SignatureHex),
                    Encoding.ASCII.GetBytes(expected)))
                return null;

            if (rec.LastSeenUtc < rec.StartedAtUtc) return null;
            return rec;
        }
        catch
        {
            return null;
        }
    }

    private static void PersistTrial(TrialRecord rec)
    {
        rec.StartedAtUtc = DateTime.SpecifyKind(rec.StartedAtUtc, DateTimeKind.Utc);
        rec.LastSeenUtc = DateTime.SpecifyKind(rec.LastSeenUtc, DateTimeKind.Utc);
        rec.MachineFingerprint = GetMachineFingerprint();
        rec.SignatureHex = ComputeTrialSignature(rec);
        string json = JsonSerializer.Serialize(rec);

        try
        {
            string? dir = Path.GetDirectoryName(_trialFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] prot = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), GetEntropyBytes(), DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_trialFilePath, prot);
        }
        catch { }

        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(_trialRegPathUser);
            k?.SetValue(TrialRegValue, json, RegistryValueKind.String);
        }
        catch { }

        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(_trialRegPathMachine);
            k?.SetValue(TrialRegValue, json, RegistryValueKind.String);
        }
        catch { }
    }

    private static string ComputeTrialSignature(TrialRecord rec)
    {
        string payload = $"{rec.MachineFingerprint}|{rec.StartedAtUtc.Ticks}|{rec.LastSeenUtc.Ticks}|{(rec.ExpiryPromptShown ? 1 : 0)}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(HmacSalt + "::trial::" + rec.MachineFingerprint));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }

    public static async Task<LicenseActivationResult> ActivateWithGumroadKeyAsync(string rawKey)
    {
        string key = (rawKey ?? string.Empty).Trim();
        if (key.Length < 8)
        {
            return new LicenseActivationResult
            {
                Success = false,
                Message = "Ingresa una clave de licencia válida (la recibes por correo al comprar en Gumroad)."
            };
        }

        if (!IsGumroadConfigured)
        {
            return new LicenseActivationResult
            {
                Success = false,
                Message = "El ID de producto de Gumroad aún no está configurado en esta compilación (GumroadProductId)."
            };
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ObsidianFanPro/3.3");

            // Step 1: Pre-check WITHOUT consuming an activation slot (increment_uses_count=false)
            // so refunded/disputed/over-limit keys never waste a Gumroad use count.
            var checkForm = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("product_id", GumroadProductId),
                new KeyValuePair<string, string>("license_key", key),
                new KeyValuePair<string, string>("increment_uses_count", "false")
            });

            using var checkResp = await http.PostAsync(GumroadVerifyEndpoint, checkForm);
            string checkBody = await checkResp.Content.ReadAsStringAsync();

            using var checkDoc = JsonDocument.Parse(checkBody);
            var root = checkDoc.RootElement;

            bool ok = root.TryGetProperty("success", out var sProp) && sProp.GetBoolean();
            if (!ok)
            {
                string apiMsg = root.TryGetProperty("message", out var mProp) ? (mProp.GetString() ?? "Clave inválida.") : "Clave inválida.";
                return new LicenseActivationResult
                {
                    Success = false,
                    Message = $"Gumroad rechazó la clave: {apiMsg}"
                };
            }

            int currentUses = root.TryGetProperty("uses", out var uProp) && uProp.TryGetInt32(out int uVal) ? uVal : 0;
            string email = "Pro User";

            if (root.TryGetProperty("purchase", out var purchase))
            {
                if (purchase.TryGetProperty("refunded", out var rProp) && rProp.GetBoolean())
                    return new LicenseActivationResult { Success = false, Message = "Esta licencia fue reembolsada y ya no es válida." };

                if (purchase.TryGetProperty("chargebacked", out var cProp) && cProp.GetBoolean())
                    return new LicenseActivationResult { Success = false, Message = "Esta licencia fue anulada por contracargo." };

                if (purchase.TryGetProperty("disputed", out var dProp) && dProp.GetBoolean())
                    return new LicenseActivationResult { Success = false, Message = "Esta licencia se encuentra en disputa." };

                if (purchase.TryGetProperty("email", out var eProp) && !string.IsNullOrWhiteSpace(eProp.GetString()))
                    email = eProp.GetString()!;
            }

            if (currentUses >= MaxActivationsPerKey)
            {
                return new LicenseActivationResult
                {
                    Success = false,
                    UsesCount = currentUses,
                    Message = $"Esta clave ya alcanzó el límite máximo de {MaxActivationsPerKey} equipos activados (usos registrados: {currentUses}).\n\nCada licencia individual cubre hasta {MaxActivationsPerKey} equipos."
                };
            }

            // Step 2: Key is valid, not refunded, and under the device limit -> now consume 1 activation.
            var incForm = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("product_id", GumroadProductId),
                new KeyValuePair<string, string>("license_key", key),
                new KeyValuePair<string, string>("increment_uses_count", "true")
            });

            using var incResp = await http.PostAsync(GumroadVerifyEndpoint, incForm);
            string incBody = await incResp.Content.ReadAsStringAsync();
            int uses = currentUses + 1;
            try
            {
                using var incDoc = JsonDocument.Parse(incBody);
                if (incDoc.RootElement.TryGetProperty("uses", out var incU) && incU.TryGetInt32(out int incUVal))
                    uses = incUVal;
            }
            catch { }

            SaveLocalHardwareBoundLicense(key, email);
            RefreshLocalLicenseStatus();

            return new LicenseActivationResult
            {
                Success = true,
                UsesCount = uses,
                Message = $"¡ObsidianFan Pro activado correctamente en este equipo! (Activación {uses} de {MaxActivationsPerKey}).\n\nTodos los temas OLED, el gráfico térmico en vivo, la auditoría completa y perfiles ilimitados están desbloqueados."
            };
        }
        catch (HttpRequestException)
        {
            return new LicenseActivationResult
            {
                Success = false,
                Message = "No se pudo conectar con Gumroad. Verifica tu conexión a internet e inténtalo de nuevo (solo se requiere internet la primera vez para activar)."
            };
        }
        catch (TaskCanceledException)
        {
            return new LicenseActivationResult
            {
                Success = false,
                Message = "Tiempo de espera agotado al contactar con Gumroad. Intenta nuevamente."
            };
        }
        catch (Exception ex)
        {
            return new LicenseActivationResult
            {
                Success = false,
                Message = $"Error al verificar la licencia: {ex.Message}"
            };
        }
    }

    public static void DeactivateLocalLicense()
    {
        try
        {
            if (File.Exists(LicenseFilePath))
                File.Delete(LicenseFilePath);
        }
        catch { }

        _cachedProUnlocked = false;
        _cachedRecord = null;
    }

    public static string GetShortHardwareId()
    {
        string fp = GetMachineFingerprint();
        return fp.Length >= 12 ? $"{fp[..4]}-{fp[4..8]}-{fp[8..12]}" : fp;
    }

    private static void SaveLocalHardwareBoundLicense(string rawKey, string email)
    {
        string hw = GetMachineFingerprint();
        DateTime now = DateTime.UtcNow;
        string masked = MaskKey(rawKey);

        var rec = new LocalLicenseRecord
        {
            LicenseKeyMasked = masked,
            BuyerEmail = email,
            MachineFingerprint = hw,
            ActivatedAtUtc = now,
            SignatureHex = ComputeSignature(masked, email, hw, now)
        };

        string? dir = Path.GetDirectoryName(LicenseFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(rec);
        byte[] plainBytes = Encoding.UTF8.GetBytes(json);
        byte[] protectedBytes = ProtectedData.Protect(plainBytes, GetEntropyBytes(), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(LicenseFilePath, protectedBytes);
    }

    private static string GetMachineFingerprint()
    {
        string machineGuid = string.Empty;
        string cpuId = string.Empty;
        string baseboard = string.Empty;

        try
        {
            using var k1 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = k1?.GetValue("MachineGuid")?.ToString() ?? string.Empty;
        }
        catch { }

        try
        {
            using var k2 = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            baseboard = (k2?.GetValue("BaseBoardProduct")?.ToString() ?? "") + "|" +
                        (k2?.GetValue("SystemProductName")?.ToString() ?? "");
        }
        catch { }

        try
        {
            using var k3 = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpuId = k3?.GetValue("ProcessorNameString")?.ToString() ?? string.Empty;
        }
        catch { }

        // Note: Intentionally exclude Environment.MachineName so renaming the PC
        // never invalidates a paid Pro license or flags the 14-day trial as Tampered.
        string raw = $"{machineGuid}::{baseboard}::{cpuId}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash);
    }

    private static string ComputeSignature(string maskedKey, string email, string hwFp, DateTime utc)
    {
        string payload = $"{maskedKey}|{email}|{hwFp}|{utc:O}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(HmacSalt + hwFp));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }

    private static byte[] GetEntropyBytes() =>
        SHA256.HashData(Encoding.UTF8.GetBytes(HmacSalt + GetMachineFingerprint()));

    private static string MaskKey(string key)
    {
        if (key.Length <= 8) return "****";
        return $"{key[..4]}...{key[^4..]}";
    }
}
