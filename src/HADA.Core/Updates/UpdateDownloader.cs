using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HADA.Core.Updates;

/// <summary>The kinds of package HADA is installed from, and so updates itself from.</summary>
public enum PackageKind
{
    /// <summary>The Windows installer.</summary>
    Msi,

    /// <summary>A Linux program in one file, run without installing.</summary>
    AppImage,

    /// <summary>A package for Debian, Ubuntu and the systems built on them.</summary>
    Deb,

    /// <summary>A package for Fedora, openSUSE and the systems built on them.</summary>
    Rpm,

    /// <summary>A macOS disk image with the app on it.</summary>
    Dmg,
}

/// <summary>Where HADA's releases are published.</summary>
public static partial class HadaReleases
{
    public const string Repository = "inowakowski/home-assistant-desktop-app";

    public const string ChecksumsName = "SHA256SUMS.txt";

    /// <summary>The project's page; release pages live below it.</summary>
    public static Uri Site { get; } = new($"https://github.com/{Repository}/");

    /// <summary>GitHub's list of releases, newest first.</summary>
    public static Uri Api { get; } = new($"https://api.github.com/repos/{Repository}/releases?per_page=30");

    /// <summary>Below this, <c>v0.4.0/HADA-0.4.0-x64.msi</c> and so on.</summary>
    public static Uri Downloads { get; } = new(Site, "releases/download/");

    /// <summary>Whether a text is a version as releases are numbered: three numbers, nothing else.</summary>
    public static bool IsVersion(string? text) => text is not null && VersionPattern().IsMatch(text);

    /// <summary>The installer for a computer: ARM64 Windows gets the ARM64 one, everything else x64.</summary>
    public static string InstallerName(string version, Architecture architecture) => PackageNames(version, architecture, PackageKind.Msi)[0];

    /// <summary>
    /// The names a release may give a package of this kind, the one it is given now first. The packages of systems
    /// nobody has tried HADA on by hand yet say so: <c>HADA-1.6.0-linux-x64-untested.deb</c>. Once tried, the same
    /// package is published without <c>-untested</c>, so an installed copy looks for both.
    /// </summary>
    public static IReadOnlyList<string> PackageNames(string version, Architecture architecture, PackageKind kind)
    {
        var processor = architecture == Architecture.Arm64 ? "arm64" : "x64";
        var (system, extension) = kind switch
        {
            PackageKind.AppImage => ("linux-", ".AppImage"),
            PackageKind.Deb => ("linux-", ".deb"),
            PackageKind.Rpm => ("linux-", ".rpm"),
            PackageKind.Dmg => ("macos-", ".dmg"),
            _ => (string.Empty, ".msi"),
        };

        var tested = $"HADA-{version}-{system}{processor}{extension}";
        var untested = $"HADA-{version}-{system}{processor}-untested{extension}";
        return IsTriedByHand(kind) ? [tested] : [untested, tested];
    }

    /// <summary>Whether HADA was tried by hand on the system this kind of package is for. So far only on Windows.</summary>
    public static bool IsTriedByHand(PackageKind kind) => kind == PackageKind.Msi;

    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}$")]
    private static partial Regex VersionPattern();
}

/// <summary>
/// An installer that was downloaded and found to match its published checksum. On Windows nobody can change,
/// replace or delete the file until this is disposed; elsewhere it lies in a folder only the user may enter. Either
/// way, what is started is what was checked.
/// </summary>
public sealed class DownloadedInstaller : IDisposable
{
    private readonly FileStream _lock;

    internal DownloadedInstaller(string path, FileStream readLock)
    {
        Path = path;
        _lock = readLock;
    }

    public string Path { get; }

    public void Dispose() => _lock.Dispose();
}

/// <summary>Downloads a release's installer and checks it against the checksums published with the release.</summary>
public static class UpdateDownloader
{
    private const int BufferSize = 81920;
    private const int Sha256HexLength = 64;

    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    /// <param name="downloads">Where releases are; <see cref="HadaReleases.Downloads"/> outside tests.</param>
    /// <param name="folder">Where to put the installer. Created when missing; an older download of the same name is replaced.</param>
    /// <param name="progress">Told the fraction downloaded, 0 to 1, when the server says how large the file is.</param>
    /// <param name="kind">The kind of package this copy of HADA was installed from.</param>
    /// <exception cref="ArgumentException"><paramref name="version"/> is not a version.</exception>
    /// <exception cref="HttpRequestException">The release, its checksums or the installer cannot be fetched.</exception>
    /// <exception cref="InvalidDataException">The release lists no checksum for the installer, or the download does not match it.</exception>
    /// <exception cref="IOException">The installer cannot be written, e.g. because an earlier download is still in use.</exception>
    public static async Task<DownloadedInstaller> DownloadAsync(
        HttpClient http,
        Uri downloads,
        string version,
        Architecture architecture,
        string folder,
        IProgress<double>? progress = null,
        PackageKind kind = PackageKind.Msi,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(downloads);

        // The version ends up in an address and a file name; anything but digits and dots has no business there.
        if (!HadaReleases.IsVersion(version))
        {
            throw new ArgumentException($"'{version}' is not a version.", nameof(version));
        }

        const long MaxChecksumsBytes = 256 * 1024;
        const long MaxInstallerBytes = 512L * 1024 * 1024;

        var names = HadaReleases.PackageNames(version, architecture, kind);
        var release = new Uri(downloads, $"v{version}/");

        // Checksums first: without one there is nothing to check the download against, so no point in downloading.
        // They also say which of the names the release gave the package.
        string checksumsText;
        using (var checksumResponse = await http
            .GetAsync(new Uri(release, HadaReleases.ChecksumsName), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false))
        {
            checksumResponse.EnsureSuccessStatusCode();
            if (checksumResponse.Content.Headers.ContentLength > MaxChecksumsBytes)
            {
                throw new InvalidDataException($"The published {HadaReleases.ChecksumsName} is unexpectedly large.");
            }

            var bytes = await checksumResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (bytes.Length > MaxChecksumsBytes)
            {
                throw new InvalidDataException($"The published {HadaReleases.ChecksumsName} is unexpectedly large.");
            }

            checksumsText = System.Text.Encoding.UTF8.GetString(bytes);
        }

        var checksums = ParseChecksums(checksumsText);
        if (names.FirstOrDefault(checksums.ContainsKey) is not { } name)
        {
            throw new InvalidDataException($"The release publishes no checksum for {names[0]}.");
        }

        var expected = checksums[name];
        AppFolders.CreatePrivate(folder);
        var path = Path.Combine(folder, name);
        try
        {
            using (var response = await http
                .GetAsync(new Uri(release, name), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                if (total > MaxInstallerBytes)
                {
                    throw new InvalidDataException($"The downloaded {name} exceeds the maximum allowed size.");
                }

                var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
                    await using (target.ConfigureAwait(false))
                    {
                        var buffer = new byte[BufferSize];
                        long written = 0;
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            written += read;
                            if (written > MaxInstallerBytes)
                            {
                                throw new InvalidDataException($"The downloaded {name} exceeds the maximum allowed size.");
                            }

                            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            if (total is > 0)
                            {
                                progress?.Report((double)written / total.Value);
                            }
                        }
                    }
                }
            }

            // Opened for reading with writers shut out, hashed through that very handle, and kept open by the
            // result: the file cannot be swapped between the check and the installer starting.
            var readLock = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            try
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(readLock, cancellationToken).ConfigureAwait(false));
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"The downloaded {name} does not match its published checksum and was deleted.");
                }

                return new DownloadedInstaller(path, readLock);
            }
            catch
            {
                await readLock.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            // Half a download, or one that failed the check, is of no use to anybody.
            TryDelete(path);
            throw;
        }
    }

    /// <summary>
    /// Reads a <c>sha256sum</c> listing: a hash, then the file name, optionally marked with <c>*</c>.
    /// Lines that are anything else are skipped.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseChecksums(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf(' ', StringComparison.Ordinal);
            if (separator != Sha256HexLength || line.AsSpan(0, separator).ContainsAnyExcept(HexDigits))
            {
                continue;
            }

            var name = line[separator..].TrimStart().TrimStart('*');
            if (name.Length > 0)
            {
                checksums[name] = line[..separator];
            }
        }

        return checksums;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still held by an installer started from an earlier download; it is not this download's to delete.
        }
    }
}
