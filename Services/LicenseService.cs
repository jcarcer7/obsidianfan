using System;
using System.Collections.Generic;
using System.IO;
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
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ObsidianFanPro/3.1");

            var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("product_id", GumroadProductId),
                new KeyValuePair<string, string>("license_key", key),
                new KeyValuePair<string, string>("increment_uses_count", "true")
            });

            using var resp = await http.PostAsync(GumroadVerifyEndpoint, form);
            string body = await resp.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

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

            int uses = root.TryGetProperty("uses", out var uProp) && uProp.TryGetInt32(out int uVal) ? uVal : 1;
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

            if (uses > MaxActivationsPerKey)
            {
                return new LicenseActivationResult
                {
                    Success = false,
                    UsesCount = uses,
                    Message = $"Esta clave ya alcanzó el límite máximo de {MaxActivationsPerKey} equipos activados (usos registrados: {uses}).\n\nCada licencia individual cubre hasta {MaxActivationsPerKey} equipos."
                };
            }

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

        string raw = $"{machineGuid}::{baseboard}::{cpuId}::{Environment.MachineName}";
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
