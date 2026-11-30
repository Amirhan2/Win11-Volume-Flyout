using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace VolumeFlyout.Media;

/// <summary>
/// Превращает AppUserModelID медиа-сеанса в человекочитаемое имя приложения.
/// Порядок: реестр AppUserModelId → совпадение по AUMID живого процесса → словарь известных.
/// </summary>
internal static class AppDisplayName
{
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly Dictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Microsoft Edge",
        ["chrome"] = "Google Chrome",
        ["firefox"] = "Firefox",
        ["308046B0AF4A39CB"] = "Firefox",
        ["Spotify"] = "Spotify",
        ["SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"] = "Spotify",
        ["YandexMusic"] = "Яндекс Музыка",
        ["YandexMusicDesktop"] = "Яндекс Музыка",
        ["Microsoft.ZuneMusic"] = "Media Player",
        ["Microsoft.Media.Player"] = "Media Player",
        ["wmplayer"] = "Windows Media Player",
        ["vlc"] = "VLC",
        ["foobar2000"] = "foobar2000",
        ["AIMP"] = "AIMP",
        ["Telegram"] = "Telegram",
    };

    public static string Resolve(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return string.Empty;
        }

        aumid = aumid.Trim();

        lock (Cache)
        {
            if (Cache.TryGetValue(aumid, out var cached))
            {
                return cached;
            }
        }

        var name = FromRegistry(aumid)
                   ?? FromPackage(aumid)
                   ?? FromPackageRegistry(aumid)
                   ?? FromRunningProcess(aumid)
                   ?? FromKnown(aumid)
                   ?? string.Empty;

        if (name.Length > 0)
        {
            lock (Cache)
            {
                Cache[aumid] = name;
            }
        }

        return name;
    }

    private static string? FromRegistry(string aumid)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey($@"Software\Classes\AppUserModelId\{aumid}");
                if (key?.GetValue("DisplayName") is not string display || display.Length == 0)
                {
                    continue;
                }

                var resolved = display.StartsWith('@') ? LoadIndirect(display) : display;
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved.Trim();
                }
            }
            catch
            {
                // реестр может быть недоступен — не критично
            }
        }

        return null;
    }

    private static string? FromRunningProcess(string aumid)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return null;
        }

        foreach (var process in processes)
        {
            try
            {
                var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)process.Id);
                if (handle == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    var processAumid = TryGetAumid(handle);
                    if (!MatchesAumid(aumid, processAumid, process))
                    {
                        continue;
                    }

                    return DescribeProcess(process);
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                // защищённые процессы и гонки при выходе — пропускаем
            }
            finally
            {
                process.Dispose();
            }
        }

        return null;
    }

    /// <summary>
    /// SMTC для распакованных приложений отдаёт только имя exe ("MediaTest.exe"),
    /// а GetApplicationUserModelId — полный путь. Сравниваем и по имени файла.
    /// </summary>
    private static bool MatchesAumid(string aumid, string? processAumid, Process process)
    {
        if (string.Equals(processAumid, aumid, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (aumid.Contains('\\') || aumid.Contains('/'))
        {
            return false;
        }

        if (processAumid is not null
            && string.Equals(Path.GetFileName(processAumid), aumid, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
               && string.Equals(process.ProcessName + ".exe", aumid, StringComparison.OrdinalIgnoreCase);
    }

    private static string? DescribeProcess(Process process)
    {
        try
        {
            var info = process.MainModule?.FileVersionInfo;
            var description = info?.FileDescription?.Trim();
            if (IsUseful(description))
            {
                return description;
            }

            var product = info?.ProductName?.Trim();
            if (IsUseful(product))
            {
                return product;
            }
        }
        catch
        {
            // нет доступа к модулю — падаем на имя процесса
        }

        return string.IsNullOrWhiteSpace(process.ProcessName) ? null : process.ProcessName;
    }

    /// <summary>Отсекает описания вида «Microsoft® Windows® Operating System».</summary>
    private static bool IsUseful(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return !value.Contains("Operating System", StringComparison.OrdinalIgnoreCase)
               && !value.Contains("Операционная система", StringComparison.OrdinalIgnoreCase)
               && !value.Contains("Windows Runtime", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Для упакованных приложений ("Name_publisher!App") — локализованное имя из манифеста пакета.
    /// </summary>
    private static string? FromPackage(string aumid)
    {
        var bang = aumid.IndexOf('!');
        if (bang <= 0)
        {
            return null;
        }

        var familyName = aumid[..bang];
        if (!familyName.Contains('_'))
        {
            return null;
        }

        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty, familyName))
            {
                var display = package.DisplayName?.Trim();
                if (IsUseful(display)
                    && !display!.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                {
                    return display;
                }
            }
        }
        catch
        {
            // PackageManager недоступен — идём дальше по фолбэкам
        }

        return null;
    }

    /// <summary>
    /// Резервный путь для упакованных приложений: DisplayName из реестра пакета.
    /// </summary>
    private static string? FromPackageRegistry(string aumid)
    {
        var bang = aumid.IndexOf('!');
        if (bang <= 0)
        {
            return null;
        }

        var familyName = aumid[..bang];
        var lastUnderscore = familyName.LastIndexOf('_');
        if (lastUnderscore <= 0)
        {
            return null;
        }

        // PackageFullName = Name_Version_Arch_ResourceId_PublisherId
        var packageName = familyName[..lastUnderscore];
        var publisherId = familyName[(lastUnderscore + 1)..];

        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (packages is null)
            {
                return null;
            }

            foreach (var fullName in packages.GetSubKeyNames())
            {
                if (!fullName.StartsWith(packageName + "_", StringComparison.OrdinalIgnoreCase)
                    || !fullName.EndsWith("_" + publisherId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var key = packages.OpenSubKey(fullName);
                if (key?.GetValue("DisplayName") is not string display || display.Length == 0)
                {
                    continue;
                }

                var resolved = display.StartsWith('@') ? LoadIndirect(display) : display;
                if (!string.IsNullOrWhiteSpace(resolved)
                    && !resolved.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                {
                    return resolved.Trim();
                }
            }
        }
        catch
        {
            // реестр может быть недоступен
        }

        return null;
    }

    private static string? FromKnown(string aumid)
    {
        // "Package_8wekyb3d8bbwe!App" → пробуем и полный id, и его части
        if (Known.TryGetValue(aumid, out var direct))
        {
            return direct;
        }

        var id = aumid;
        var bang = id.IndexOf('!');
        if (bang > 0)
        {
            id = id[..bang];
        }

        var underscore = id.IndexOf('_');
        if (underscore > 0)
        {
            id = id[..underscore];
        }

        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            id = id[..^4];
        }

        if (Known.TryGetValue(id, out var known))
        {
            return known;
        }

        // имя exe как есть — но не технический хеш вида "308046B0AF4A39CB"
        return id.Length is >= 3 and <= 40 && !LooksLikeHash(id) ? id : null;
    }

    private static bool LooksLikeHash(string id)
    {
        if (id.Length < 8)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string? TryGetAumid(IntPtr processHandle)
    {
        uint length = 0;
        var result = GetApplicationUserModelId(processHandle, ref length, null);
        if (result != ErrorInsufficientBuffer || length == 0 || length > 2048)
        {
            return null;
        }

        var buffer = new StringBuilder((int)length);
        result = GetApplicationUserModelId(processHandle, ref length, buffer);
        return result == ErrorSuccess ? buffer.ToString() : null;
    }

    private static string? LoadIndirect(string source)
    {
        var buffer = new StringBuilder(1024);
        var hr = SHLoadIndirectString(source, buffer, (uint)buffer.Capacity, IntPtr.Zero);
        return hr == 0 ? buffer.ToString() : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetApplicationUserModelId(
        IntPtr processHandle,
        ref uint appUserModelIdLength,
        StringBuilder? appUserModelId);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(
        string source,
        StringBuilder outBuffer,
        uint outBufferSize,
        IntPtr reserved);
}
