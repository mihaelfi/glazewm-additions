Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-SetupJson([string] $Path) {
    try {
        $text = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false, $true))
        $value = ConvertFrom-Json -InputObject $text -ErrorAction Stop
        if ($value -isnot [pscustomobject]) { throw 'Expected a JSON object.' }
        return $value
    } catch { throw "Cannot read UTF-8 JSON in '$Path'. Check the file and retry." }
}

function Write-SetupJson($Path, $Value) {
    $json = ConvertTo-Json -InputObject $Value -Depth 100
    [IO.File]::WriteAllText($Path, "$json`r`n", [Text.UTF8Encoding]::new($false))
}

# Non-elevated Windows PowerShell can see a UIAccess process but get no Path for it.
# Keep the exact executable check even then. Never identify an app by name alone.
function Get-SetupProcessPath($Process) {
    try { $path = $Process.Path } catch { $path = $null }
    if ($path) { return $path }
    if (!('GlazeImagePath' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class GlazeImagePath {
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    public static string Get(int pid) {
        IntPtr handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero) return null;
        try {
            int size = 32768;
            var path = new StringBuilder(size);
            return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
        } finally { CloseHandle(handle); }
    }
}
'@
    }
    return [GlazeImagePath]::Get($Process.Id)
}

function Get-PlainFiles([string] $Root) {
    $directory = Get-Item -LiteralPath $Root -Force
    if (!$directory.PSIsContainer -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular directory at $Root."
    }
    foreach ($entry in Get-ChildItem -LiteralPath $Root -Force) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Package files must be regular files or directories. Found $($entry.FullName)."
        }
        if ($entry.PSIsContainer) { Get-PlainFiles $entry.FullName }
        else { $entry }
    }
}

function Get-BundleFileIndex([string] $Root) {
    $rootPath = (Get-Item -LiteralPath $Root).FullName.TrimEnd('\')
    $index = @{}
    foreach ($file in Get-PlainFiles $rootPath) {
        $relative = $file.FullName.Substring($rootPath.Length + 1).Replace('\', '/')
        if ($relative -ne 'bundle.json') { $index.Add($relative, $file.FullName) }
    }
    return $index
}

# Zips a bundle folder for transfer: every file Get-PlainFiles sees (hidden ones too), sorted, with / separators and UTF-8
# names. Compress-Archive in Windows PowerShell 5.1 drops hidden files, writes \ separators and marks no UTF-8 names.
function New-ReleaseZip([string] $Source, [string] $Destination) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $rootPath = (Get-Item -LiteralPath $Source).FullName.TrimEnd('\')
    $files = @(Get-PlainFiles $rootPath | ForEach-Object {
        [pscustomobject] @{ Name = $_.FullName.Substring($rootPath.Length + 1).Replace('\', '/'); Path = $_.FullName }
    } | Sort-Object { $_.Name } -CaseSensitive)
    $stream = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew)
    try {
        $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
        try {
            foreach ($file in $files) {
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.Path, $file.Name, [IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    return $files.Count
}

function Read-SetupBundle([string] $Root) {
    $index = Get-BundleFileIndex $Root
    $manifest = Read-SetupJson (Join-Path $Root 'bundle.json')
    if ($manifest.format -ne 1 -or $manifest.architecture -ne 'x64' -or $manifest.kind -notin @('full', 'update')) {
        throw 'This installer requires a format 1 x64 bundle.'
    }
    if (!($manifest.version -as [version])) { throw 'Invalid bundle version.' }

    $required = @{
        glazewm = 'setup.msi'; zebar = 'setup.msi'; webview2 = 'setup.exe'; vcredist = 'setup.exe'
        launcher = 'GlazeLauncher.exe', 'GlazeLauncher.runtimeconfig.json', 'GlazeSupervisor.exe', 'GlazeBrowserHost.exe', 'coreclr.dll', 'e_sqlite3.dll'
        index = 'GlazeIndex.exe'; collector = 'zebar-cpu-collector.exe'; widgets = 'dist/bar.html'
        browser = 'extension/manifest.json', 'GlazeLauncher.crx'
        vscode = 'glazelauncher.vsix'
    }
    # Components a full bundle may leave out (bundles made before New-Bundle.ps1 always added them).
    $optional = @('browser', 'vscode')
    $components = @{}
    $seen = @{}
    foreach ($component in $manifest.components) {
        $id = [string] $component.id
        if (!$required.ContainsKey($id) -or $components.ContainsKey($id) -or !($component.version -as [version])) {
            throw "Invalid or duplicate component '$id'."
        }
        if ($manifest.kind -eq 'update' -and $id -in @('glazewm', 'zebar', 'webview2', 'vcredist')) {
            throw "Vendor package '$id' belongs in a full bundle."
        }
        foreach ($file in $component.files) {
            $key = [string] $file.path
            if (!$key.StartsWith("payload/$id/", [StringComparison]::OrdinalIgnoreCase) -or
                $seen.ContainsKey($key) -or !$index.ContainsKey($key) -or $file.sha256 -notmatch '^[a-f0-9]{64}$') {
                throw "Invalid, duplicate, or missing bundle file '$key'."
            }
            if ((Get-FileHash -LiteralPath $index[$key] -Algorithm SHA256).Hash -ne $file.sha256) {
                throw "SHA-256 mismatch for '$key'."
            }
            $seen[$key] = $true
        }
        foreach ($name in $required[$id]) {
            if (!$seen.ContainsKey("payload/$id/$name")) { throw "Component '$id' is missing '$name'." }
        }
        if ($id -eq 'launcher') {
            $runtime = Read-SetupJson $index['payload/launcher/GlazeLauncher.runtimeconfig.json']
            if ('Microsoft.WindowsDesktop.App' -notin @($runtime.runtimeOptions.includedFrameworks.name)) {
                throw 'GlazeLauncher must be a self-contained Windows Desktop publish.'
            }
        }
        # The versions New-Bundle.ps1 read from the payload's programs must still be theirs.
        if ($component.PSObject.Properties['build'] -and $component.build -and $component.build.PSObject.Properties['fileVersions']) {
            foreach ($entry in $component.build.fileVersions.PSObject.Properties) {
                $key = "payload/$id/$($entry.Name)"
                if (!$index.ContainsKey($key)) { throw "Component '$id' records a version for the missing file '$($entry.Name)'." }
                $actual = Get-FileProductVersion $index[$key]
                if ($actual -ne [string] $entry.Value) {
                    throw "Component '$id': $($entry.Name) is version '$actual', but the manifest says '$($entry.Value)'."
                }
            }
        }
        $components.Add($id, $component)
    }
    if ($components.Count -eq 0 -or $seen.Count -ne $index.Count) { throw 'The manifest must list every payload file.' }
    if ($manifest.kind -eq 'full') {
        foreach ($id in $required.Keys) {
            if (!$components.ContainsKey($id) -and $id -notin $optional) { throw "The full bundle is missing '$id'." }
        }
        if (!$seen.ContainsKey('payload/widgets/zpack.json')) { throw 'The full bundle must include the widget manifest.' }
    }
    return [pscustomobject]@{ Manifest = $manifest; Components = $components }
}

function Get-FileProductVersion([string] $Path) {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).ProductVersion
    if ($version) { $version.Trim() } else { '' }
}

# Where a build came from: the commit of the repository holding $Path, and whether tracked files differ from it.
function Get-GitSource([string] $Path) {
    if (!(Get-Command git -ErrorAction SilentlyContinue)) { return $null }
    $directory = if (Test-Path -LiteralPath $Path -PathType Leaf) { Split-Path -Parent $Path } else { $Path }
    # An extracted signed extension can live outside Git. In Windows PowerShell 5.1
    # redirected git stderr can throw before the exit code check below.
    try { $commit = (& git -C $directory rev-parse --verify HEAD 2>$null) }
    catch [System.Management.Automation.RemoteException] { return $null }
    if ($LASTEXITCODE -ne 0 -or !$commit) { return $null }
    $changes = @(& git -C $directory status --porcelain --untracked-files=no 2>$null)
    [ordered]@{ commit = ([string] $commit).Trim(); dirty = $changes.Count -gt 0 }
}

# A warning when a built payload is older than the last commit to its source folder (a forgotten rebuild).
function Get-StalePayloadWarning([string] $Name, [string[]] $PayloadFiles, [string] $SourceFolder) {
    if (!(Get-Command git -ErrorAction SilentlyContinue) -or !(Test-Path -LiteralPath $SourceFolder)) { return }
    $stamp = (& git -C $SourceFolder log -1 --format=%ct -- . 2>$null)
    if ($LASTEXITCODE -ne 0 -or !$stamp) { return }
    $committed = [DateTimeOffset]::FromUnixTimeSeconds([long] $stamp).UtcDateTime
    $newest = @($PayloadFiles | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } |
        Sort-Object -Descending | Select-Object -First 1)
    if ($newest.Count -and $newest[0] -lt $committed) {
        "$Name was built $($newest[0].ToString('u')), before the last commit to $SourceFolder ($($committed.ToString('u'))). Rebuild it."
    }
}

# Which of these paths (the build PC's profile and checkouts) a payload file contains, as UTF-8 or UTF-16 text. Compilers
# embed source and debug paths, which would carry the build PC's user name and folders to every target.
function Find-BuildPaths([string] $Path, [string[]] $Needles) {
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $text = $latin1.GetString([IO.File]::ReadAllBytes($Path))
    foreach ($needle in @($Needles | Where-Object { $_ } | Select-Object -Unique)) {
        foreach ($encoding in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode)) {
            if ($text.IndexOf($latin1.GetString($encoding.GetBytes($needle)), [StringComparison]::OrdinalIgnoreCase) -ge 0) { $needle; break }
        }
    }
}

# A registry value ('(default)' for the key's own), or $null when the key or the value is missing. Get-ItemPropertyValue
# throws for a missing value under $ErrorActionPreference Stop, even with -ErrorAction SilentlyContinue.
function Get-RegistryValue([string] $Path, [string] $Name) {
    $key = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($key -is [Microsoft.Win32.RegistryKey]) { $key.GetValue($(if ($Name -eq '(default)') { '' } else { $Name })) }
}

# Compares installed files with a bundle component's files under payload/<id>/<Prefix> (setup installs them below $Target).
# Files in $Skip (relative to the prefix) are ones setup rewrites for the PC. Read-only; used by the installation check.
function Compare-InstalledFiles($Component, [string] $Target, [string] $Prefix = '', [string[]] $Skip = @()) {
    $start = "payload/$($Component.id)/$Prefix"
    $missing = [Collections.Generic.List[string]]::new()
    $different = [Collections.Generic.List[string]]::new()
    $checked = 0
    foreach ($file in $Component.files) {
        if (!$file.path.StartsWith($start, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $relative = $file.path.Substring($start.Length)
        if ($relative -in $Skip) { continue }
        $checked++
        $path = Join-Path $Target ($relative.Replace('/', '\'))
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { $missing.Add($relative) }
        elseif ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.sha256) { $different.Add($relative) }
    }
    [pscustomobject] @{ Checked = $checked; Missing = @($missing); Different = @($different) }
}

function Assert-SetupDependencies($Components, [hashtable] $Versions) {
    foreach ($component in $Components) {
        foreach ($dependency in $component.requires.PSObject.Properties) {
            $actual = $Versions[$dependency.Name]
            if (!$actual -or [version] $actual -ne [version] $dependency.Value) {
                throw "Component '$($component.id)' requires $($dependency.Name) $($dependency.Value). Bundle matching components together."
            }
        }
    }
}

# ---- browser extension packages (CRX3) ----

function Initialize-GlazeCrx {
    if ('GlazeCrx' -as [type]) { return }
    # Windows PowerShell compiles against .NET Framework assemblies by name; PowerShell 7 references the runtime's own.
    $references = if ($PSVersionTable.PSEdition -eq 'Desktop') { @{ ReferencedAssemblies = @('System.Core', 'System.Security') } } else { @{} }
    Add-Type @references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// CRX3, the package format of Chrome and Edge extensions (Chromium's components/crx_file): "Cr24", version 3, the header
// length, a CrxFileHeader protobuf, then the zip. The header holds the RSA public key and a PKCS#1 SHA-256 signature over
// "CRX3 SignedData\0" + the signed header data's length + the signed header data (the 16-byte crx id) + the zip.
public static class GlazeCrx {
    static readonly byte[] Context = Encoding.ASCII.GetBytes("CRX3 SignedData\0");

    public sealed class Package {
        public string Id;
        public string PublicKey;
        public bool SignatureValid;
        public byte[] Zip;
    }

    public static byte[] PemBody(string pem, string label) {
        string begin = "-----BEGIN " + label + "-----", end = "-----END " + label + "-----";
        int a = pem.IndexOf(begin, StringComparison.Ordinal), b = pem.IndexOf(end, StringComparison.Ordinal);
        if (a < 0 || b < a) throw new InvalidDataException("Expected a PEM " + label + ".");
        return Convert.FromBase64String(pem.Substring(a + begin.Length, b - a - begin.Length).Replace("\r", "").Replace("\n", "").Trim());
    }

    public static RSA LoadPrivateKey(string pem) {
        var key = CngKey.Import(PemBody(pem, "PRIVATE KEY"), CngKeyBlobFormat.Pkcs8PrivateBlob);
        return new RSACng(key);
    }

    // ---- DER ----
    static byte[] Tlv(byte tag, byte[] value) {
        var o = new MemoryStream();
        o.WriteByte(tag);
        int n = value.Length;
        if (n < 0x80) o.WriteByte((byte)n);
        else if (n < 0x100) { o.WriteByte(0x81); o.WriteByte((byte)n); }
        else if (n < 0x10000) { o.WriteByte(0x82); o.WriteByte((byte)(n >> 8)); o.WriteByte((byte)n); }
        else { o.WriteByte(0x83); o.WriteByte((byte)(n >> 16)); o.WriteByte((byte)(n >> 8)); o.WriteByte((byte)n); }
        o.Write(value, 0, n);
        return o.ToArray();
    }
    static byte[] Concat(params byte[][] parts) {
        var o = new MemoryStream();
        foreach (var p in parts) o.Write(p, 0, p.Length);
        return o.ToArray();
    }
    static byte[] Integer(byte[] magnitude) {
        int i = 0;
        while (i < magnitude.Length - 1 && magnitude[i] == 0) i++;
        var trimmed = new byte[magnitude.Length - i];
        Array.Copy(magnitude, i, trimmed, 0, trimmed.Length);
        return Tlv(0x02, (trimmed[0] & 0x80) != 0 ? Concat(new byte[] { 0 }, trimmed) : trimmed);
    }
    static readonly byte[] RsaAlgorithm = Tlv(0x30, Concat(
        Tlv(0x06, new byte[] { 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x01 }), new byte[] { 0x05, 0x00 }));

    /// The DER SubjectPublicKeyInfo of an RSA key: what manifest.json's "key" holds, base64.
    public static byte[] PublicKeyInfo(RSA rsa) {
        var p = rsa.ExportParameters(false);
        var key = Tlv(0x30, Concat(Integer(p.Modulus), Integer(p.Exponent)));
        return Tlv(0x30, Concat(RsaAlgorithm, Tlv(0x03, Concat(new byte[] { 0 }, key))));
    }

    static int ReadTlv(byte[] d, int at, out byte tag, out int start, out int length) {
        tag = d[at];
        int n = d[at + 1], pos = at + 2;
        if (n >= 0x80) {
            int count = n & 0x7F;
            n = 0;
            for (int k = 0; k < count; k++) n = (n << 8) | d[pos++];
        }
        start = pos;
        length = n;
        return pos + n;
    }
    static RSA PublicKey(byte[] spki) {
        byte tag; int start, length;
        ReadTlv(spki, 0, out tag, out start, out length);                 // SubjectPublicKeyInfo
        int next = ReadTlv(spki, start, out tag, out start, out length);  // AlgorithmIdentifier
        ReadTlv(spki, next, out tag, out start, out length);              // BIT STRING
        ReadTlv(spki, start + 1, out tag, out start, out length);         // RSAPublicKey
        next = ReadTlv(spki, start, out tag, out start, out length);
        var modulus = Trim(spki, start, length);
        ReadTlv(spki, next, out tag, out start, out length);
        var exponent = Trim(spki, start, length);
        var rsa = new RSACng();
        rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = exponent });
        return rsa;
    }
    static byte[] Trim(byte[] d, int start, int length) {
        while (length > 1 && d[start] == 0) { start++; length--; }
        var r = new byte[length];
        Array.Copy(d, start, r, 0, length);
        return r;
    }

    /// The extension id of a public key: the first 16 bytes of its SHA-256, each hex digit as a letter a-p.
    public static string Id(byte[] spki) {
        byte[] hash;
        using (var sha = SHA256.Create()) hash = sha.ComputeHash(spki);
        var s = new StringBuilder(32);
        for (int i = 0; i < 16; i++) { s.Append((char)('a' + (hash[i] >> 4))); s.Append((char)('a' + (hash[i] & 15))); }
        return s.ToString();
    }
    static byte[] CrxId(byte[] spki) {
        byte[] hash;
        using (var sha = SHA256.Create()) hash = sha.ComputeHash(spki);
        var id = new byte[16];
        Array.Copy(hash, id, 16);
        return id;
    }

    // ---- protobuf (length-delimited fields only) ----
    static void Varint(Stream o, ulong v) {
        while (v >= 0x80) { o.WriteByte((byte)(v | 0x80)); v >>= 7; }
        o.WriteByte((byte)v);
    }
    static byte[] Field(int number, byte[] value) {
        var o = new MemoryStream();
        Varint(o, ((ulong)number << 3) | 2);
        Varint(o, (ulong)value.Length);
        o.Write(value, 0, value.Length);
        return o.ToArray();
    }
    static ulong ReadVarint(byte[] d, ref int at) {
        ulong v = 0;
        for (int shift = 0; ; shift += 7) {
            byte b = d[at++];
            v |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return v;
        }
    }
    static Dictionary<int, List<byte[]>> Fields(byte[] d) {
        var r = new Dictionary<int, List<byte[]>>();
        int at = 0;
        while (at < d.Length) {
            ulong tag = ReadVarint(d, ref at);
            if ((tag & 7) != 2) throw new InvalidDataException("Unexpected protobuf wire type.");
            int n = (int)ReadVarint(d, ref at);
            var value = new byte[n];
            Array.Copy(d, at, value, 0, n);
            at += n;
            int field = (int)(tag >> 3);
            if (!r.ContainsKey(field)) r[field] = new List<byte[]>();
            r[field].Add(value);
        }
        return r;
    }
    static byte[] SignedPayload(byte[] signedHeader, byte[] zip) {
        var length = BitConverter.GetBytes((uint)signedHeader.Length);
        return Concat(Context, length, signedHeader, zip);
    }

    /// A zip of the folder's files, written by hand: sorted, stored (not compressed), dated 1980-01-01, so the same files
    /// always give the same bytes whatever the runtime.
    public static byte[] Zip(string folder) {
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var files = new List<string>(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        var names = files.ConvertAll(f => f.Substring(root.Length).Replace('\\', '/'));
        names.Sort(StringComparer.Ordinal);
        var o = new MemoryStream();
        var central = new MemoryStream();
        const ushort Version = 20, Utf8 = 0x800, Date = (0 << 9) | (1 << 5) | 1;
        foreach (var name in names) {
            var data = File.ReadAllBytes(root + name.Replace('/', '\\'));
            var nameBytes = Encoding.UTF8.GetBytes(name);
            uint crc = Crc32(data);
            uint offset = (uint)o.Length;
            var w = new BinaryWriter(o);
            w.Write(0x04034b50u); w.Write(Version); w.Write(Utf8); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)Date);
            w.Write(crc); w.Write((uint)data.Length); w.Write((uint)data.Length); w.Write((ushort)nameBytes.Length); w.Write((ushort)0);
            w.Write(nameBytes); w.Write(data); w.Flush();
            var c = new BinaryWriter(central);
            c.Write(0x02014b50u); c.Write(Version); c.Write(Version); c.Write(Utf8); c.Write((ushort)0); c.Write((ushort)0); c.Write((ushort)Date);
            c.Write(crc); c.Write((uint)data.Length); c.Write((uint)data.Length); c.Write((ushort)nameBytes.Length);
            c.Write((ushort)0); c.Write((ushort)0); c.Write((ushort)0); c.Write((ushort)0); c.Write(0u); c.Write(offset);
            c.Write(nameBytes); c.Flush();
        }
        uint centralOffset = (uint)o.Length;
        central.Position = 0;
        central.CopyTo(o);
        var e = new BinaryWriter(o);
        e.Write(0x06054b50u); e.Write((ushort)0); e.Write((ushort)0); e.Write((ushort)names.Count); e.Write((ushort)names.Count);
        e.Write((uint)central.Length); e.Write(centralOffset); e.Write((ushort)0); e.Flush();
        return o.ToArray();
    }

    static uint[] crcTable;
    static uint Crc32(byte[] data) {
        if (crcTable == null) {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++) {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            crcTable = t;
        }
        uint crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    public static byte[] Pack(string folder, string privateKeyPem) {
        using (var rsa = LoadPrivateKey(privateKeyPem)) {
            var spki = PublicKeyInfo(rsa);
            var zip = Zip(folder);
            var signedHeader = Field(1, CrxId(spki));
            var signature = rsa.SignData(SignedPayload(signedHeader, zip), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var header = Concat(Field(2, Concat(Field(1, spki), Field(2, signature))), Field(10000, signedHeader));
            return Concat(Encoding.ASCII.GetBytes("Cr24"), BitConverter.GetBytes(3u), BitConverter.GetBytes((uint)header.Length), header, zip);
        }
    }

    public static Package Read(byte[] crx) {
        if (crx.Length < 12 || Encoding.ASCII.GetString(crx, 0, 4) != "Cr24" || BitConverter.ToUInt32(crx, 4) != 3)
            throw new InvalidDataException("Not a CRX3 package.");
        int headerLength = (int)BitConverter.ToUInt32(crx, 8);
        var header = new byte[headerLength];
        Array.Copy(crx, 12, header, 0, headerLength);
        var zip = new byte[crx.Length - 12 - headerLength];
        Array.Copy(crx, 12 + headerLength, zip, 0, zip.Length);
        var fields = Fields(header);
        if (!fields.ContainsKey(2) || !fields.ContainsKey(10000)) throw new InvalidDataException("The CRX has no RSA proof or signed data.");
        var signedHeader = fields[10000][0];
        var crxId = Fields(signedHeader)[1][0];
        var result = new Package { Zip = zip };
        foreach (var proofBytes in fields[2]) {
            var proof = Fields(proofBytes);
            var spki = proof[1][0];
            if (Convert.ToBase64String(CrxId(spki)) != Convert.ToBase64String(crxId)) continue;
            using (var rsa = PublicKey(spki))
                result.SignatureValid = rsa.VerifyData(SignedPayload(signedHeader, zip), proof[2][0], HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            result.Id = Id(spki);
            result.PublicKey = Convert.ToBase64String(spki);
        }
        if (result.Id == null) throw new InvalidDataException("No proof in the CRX matches its id.");
        return result;
    }
}
'@
}

# Packs an unpacked extension folder as a CRX3 signed with the PEM (PKCS#8) private key, after checking that the key is the
# one whose public half the extension's manifest.json pins ("key"). Returns the extension id.
function New-ExtensionCrx([string] $Source, [string] $KeyPath, [string] $Destination) {
    Initialize-GlazeCrx
    $manifest = Read-SetupJson (Join-Path $Source 'manifest.json')
    $pem = [IO.File]::ReadAllText($KeyPath)
    $rsa = [GlazeCrx]::LoadPrivateKey($pem)
    try { $public = [Convert]::ToBase64String([GlazeCrx]::PublicKeyInfo($rsa)) } finally { $rsa.Dispose() }
    if (!$manifest.PSObject.Properties['key'] -or $manifest.key -cne $public) {
        throw "The private key doesn't match the extension's pinned key in manifest.json."
    }
    [IO.File]::WriteAllBytes($Destination, [GlazeCrx]::Pack($Source, $pem))
    $package = [GlazeCrx]::Read([IO.File]::ReadAllBytes($Destination))
    if (!$package.SignatureValid) { throw 'The new CRX does not verify.' }
    return $package.Id
}

# Reads a CRX3: its id, public key, whether its signature verifies, and its zip bytes.
function Read-ExtensionCrx([string] $Path) {
    Initialize-GlazeCrx
    return [GlazeCrx]::Read([IO.File]::ReadAllBytes($Path))
}

function Get-ExtensionSourceId([string] $Source) {
    Initialize-GlazeCrx
    $manifest = Read-SetupJson (Join-Path $Source 'manifest.json')
    return [GlazeCrx]::Id([Convert]::FromBase64String($manifest.key))
}

# Managed and unpacked installations must receive exactly the same files, even on a build PC without the PEM.
function Assert-ExtensionCrx([string] $Source, [string] $Path, [string] $ExpectedId) {
    $package = Read-ExtensionCrx $Path
    if (!$package.SignatureValid -or $package.Id -cne $ExpectedId) {
        throw 'Invalid browser extension signature or unexpected extension ID.'
    }
    $manifest = Read-SetupJson (Join-Path $Source 'manifest.json')
    if ($manifest.key -cne $package.PublicKey -or
        ![Linq.Enumerable]::SequenceEqual([byte[]] $package.Zip, [GlazeCrx]::Zip($Source))) {
        throw 'The signed CRX does not match the unpacked extension. Use the matching folder, including original line endings.'
    }
}

# ---- VS Code extension packages (VSIX) ----

# Packs a built VS Code extension folder (package.json, its compiled main script) as a VSIX: extension/<files> plus the
# extension.vsixmanifest and [Content_Types].xml that vsce writes, in the same reproducible zip as the CRX. It carries the
# package, the README, CHANGELOG and LICENSE (as LICENSE.txt), and out\ without tests and source maps. An extension with
# runtime dependencies needs vsce, which bundles node_modules. Returns what Read-VsCodeVsix reads back.
function New-VsCodeVsix([string] $Source, [string] $Destination) {
    Initialize-GlazeCrx
    $root = (Get-Item -LiteralPath $Source).FullName.TrimEnd('\')
    $package = Read-SetupJson (Join-Path $root 'package.json')
    foreach ($field in @('publisher', 'name', 'version', 'main')) {
        if (!$package.PSObject.Properties[$field] -or !$package.$field) { throw "The extension's package.json has no '$field'." }
    }
    if (!$package.PSObject.Properties['engines'] -or !$package.engines.PSObject.Properties['vscode']) {
        throw "The extension's package.json has no engines.vscode."
    }
    if ($package.PSObject.Properties['dependencies'] -and @($package.dependencies.PSObject.Properties).Count) {
        throw 'The extension has runtime dependencies; package it with vsce and pass the .vsix instead.'
    }
    $main = Join-Path $root ($package.main -replace '^\./', '')
    if (!(Test-Path -LiteralPath $main -PathType Leaf) -and !(Test-Path -LiteralPath "$main.js" -PathType Leaf)) {
        throw "The extension isn't built: '$($package.main)' is missing. Run npm run build in $root."
    }

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('GlazeVsix-' + [guid]::NewGuid().ToString('N'))
    try {
        $extension = Join-Path $stage 'extension'
        $null = [IO.Directory]::CreateDirectory($extension)
        foreach ($name in @('package.json', 'README.md', 'CHANGELOG.md')) {
            if (Test-Path -LiteralPath (Join-Path $root $name)) { Copy-Item -LiteralPath (Join-Path $root $name) -Destination $extension }
        }
        $license = @(Get-ChildItem -LiteralPath $root -File | Where-Object { $_.Name -match '^LICEN[CS]E(\.(md|txt))?$' } | Select-Object -First 1)
        if ($license.Count) { Copy-Item -LiteralPath $license[0].FullName -Destination (Join-Path $extension 'LICENSE.txt') }
        $out = Join-Path $root 'out'
        foreach ($file in Get-PlainFiles $out) {
            $relative = $file.FullName.Substring($root.Length + 1)
            if ($relative -like 'out\test\*' -or $file.Extension -eq '.map') { continue }
            $target = Join-Path $extension $relative
            $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $target))
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }

        $escape = { param($text) [Security.SecurityElement]::Escape([string] $text) }
        $kinds = @(if ($package.PSObject.Properties['extensionKind']) { $package.extensionKind }) -join ','
        $description = if ($package.PSObject.Properties['description']) { $package.description } else { '' }
        $displayName = if ($package.PSObject.Properties['displayName']) { $package.displayName } else { $package.name }
        $licenseLine = if ($license.Count) { "    <License>extension/LICENSE.txt</License>`n" } else { '' }
        $manifest = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n" +
            "<PackageManifest Version=`"2.0.0`" xmlns=`"http://schemas.microsoft.com/developer/vsx-schema/2011`" xmlns:d=`"http://schemas.microsoft.com/developer/vsx-schema-design/2011`">`n" +
            "  <Metadata>`n" +
            "    <Identity Language=`"en-US`" Id=`"$(& $escape $package.name)`" Version=`"$(& $escape $package.version)`" Publisher=`"$(& $escape $package.publisher)`" />`n" +
            "    <DisplayName>$(& $escape $displayName)</DisplayName>`n" +
            "    <Description xml:space=`"preserve`">$(& $escape $description)</Description>`n" +
            "    <Properties>`n" +
            "      <Property Id=`"Microsoft.VisualStudio.Code.Engine`" Value=`"$(& $escape $package.engines.vscode)`" />`n" +
            "      <Property Id=`"Microsoft.VisualStudio.Code.ExtensionKind`" Value=`"$(& $escape $kinds)`" />`n" +
            "    </Properties>`n" + $licenseLine +
            "  </Metadata>`n" +
            "  <Installation>`n    <InstallationTarget Id=`"Microsoft.VisualStudio.Code`" />`n  </Installation>`n" +
            "  <Dependencies />`n" +
            "  <Assets>`n    <Asset Type=`"Microsoft.VisualStudio.Code.Manifest`" Path=`"extension/package.json`" Addressable=`"true`" />`n  </Assets>`n" +
            "</PackageManifest>`n"
        [IO.File]::WriteAllText((Join-Path $stage 'extension.vsixmanifest'), $manifest, [Text.UTF8Encoding]::new($false))
        $types = @{ '.json' = 'application/json'; '.js' = 'application/javascript'; '.md' = 'text/markdown'; '.txt' = 'text/plain'; '.vsixmanifest' = 'text/xml' }
        $extensions = @(Get-PlainFiles $stage | ForEach-Object { $_.Extension.ToLowerInvariant() } | Sort-Object -Unique)
        $defaults = foreach ($ext in $extensions) {
            $type = if ($types.ContainsKey($ext)) { $types[$ext] } else { 'application/octet-stream' }
            "<Default Extension=`"$ext`" ContentType=`"$type`" />"
        }
        $contentTypes = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<Types xmlns=`"http://schemas.openxmlformats.org/package/2006/content-types`">" +
            ($defaults -join '') + "</Types>`n"
        [IO.File]::WriteAllText((Join-Path $stage '[Content_Types].xml'), $contentTypes, [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllBytes($Destination, [GlazeCrx]::Zip($stage))
    } finally {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
    return Read-VsCodeVsix $Destination
}

# A VSIX's identity from its extension/package.json: Id (publisher.name), Version and Engine (engines.vscode).
function Read-VsCodeVsix([string] $Path) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $zip.GetEntry('extension/package.json')
        if (!$entry) { throw "'$Path' is not a VS Code extension package (no extension/package.json)." }
        $reader = [IO.StreamReader]::new($entry.Open(), [Text.Encoding]::UTF8)
        try { $package = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
    $engine = if ($package.PSObject.Properties['engines'] -and $package.engines.PSObject.Properties['vscode']) { [string] $package.engines.vscode } else { '' }
    [pscustomobject] @{
        Id = "$($package.publisher).$($package.name)".ToLowerInvariant(); Version = [string] $package.version; Engine = $engine
    }
}

Export-ModuleMember -Function Read-SetupJson, Write-SetupJson, Get-SetupProcessPath, Get-PlainFiles, Get-BundleFileIndex, New-ReleaseZip, Read-SetupBundle, Assert-SetupDependencies,
    Get-FileProductVersion, Get-GitSource, Get-StalePayloadWarning, Find-BuildPaths, Get-RegistryValue, Compare-InstalledFiles, New-ExtensionCrx, Read-ExtensionCrx, Assert-ExtensionCrx, Get-ExtensionSourceId, New-VsCodeVsix, Read-VsCodeVsix
