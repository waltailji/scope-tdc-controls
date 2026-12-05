<#
  Compiles a mod's Source folder against the game's own assemblies, with the
  Roslyn compiler that ships with the game, to catch errors before launching UBOAT.
  Usage: powershell -NoProfile -File tools\compile-check.ps1 [-Source mod\Source] [-Game D:\...\UBOAT]
#>
param(
    [string]$Source = (Join-Path $PSScriptRoot "..\mod\Source"),
    [string]$Game = "D:\SteamLibrary\steamapps\common\UBOAT"
)
$managed = Join-Path $Game "UBOAT_Data\Managed"
$global:asmDir = $managed
[AppDomain]::CurrentDomain.add_AssemblyResolve([ResolveEventHandler]{
    param($s, $e)
    $n = $e.Name.Split(',')[0]
    $p = Join-Path $global:asmDir "$n.dll"
    if ((Test-Path $p) -and ($n -notmatch '^(mscorlib|System|System\.Core|netstandard)$')) { return [Reflection.Assembly]::LoadFile($p) }
    return $null
})
foreach ($n in "System.Runtime.CompilerServices.Unsafe", "System.Memory", "System.Collections.Immutable", "System.Reflection.Metadata", "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp") {
    $p = Join-Path $managed "$n.dll"
    if (Test-Path $p) { [void][Reflection.Assembly]::LoadFile($p) }
}

$files = Get-ChildItem $Source -Filter *.cs -Recurse
$trees = New-Object 'System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]'
$opts = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp7_3) # the game's Roslyn tops out at C# 7.3
foreach ($f in $files) {
    $text = [IO.File]::ReadAllText($f.FullName)
    $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($text, $opts, $f.FullName, $null, [Threading.CancellationToken]::None))
}
# The game compiles mods against only some assemblies (UBOAT.Game.Core.Mods.Mod.Compile): those of
# these types, "System", and what they reference in turn. Anything else (UnityEngine.ScreenCaptureModule,
# say) isn't there in the game, so it isn't here either: a mod using it fails to load.
$gameRefs = @('com.uboat.modapi', 'com.uboat.game', 'com.uboat.rendering', 'UnityEngine.CoreModule', 'UnityEngine.UI',
    'UnityEngine.VideoModule', 'UnityEngine.ParticleSystemModule', 'UnityEngine.AudioModule', 'UnityEngine.AIModule',
    'UnityEngine.AnimationModule', 'UnityEngine.TerrainModule', 'UnityEngine.TerrainPhysicsModule', 'UnityEngine.TextRenderingModule',
    'UnityEngine.WindModule', 'UnityEngine.InputLegacyModule', 'Unity.TextMeshPro', 'mscorlib', 'System', 'System.Core',
    'UnityEngine.ImageConversionModule', 'com.playway.water.Runtime', 'com.unity.postprocessing.Runtime',
    'com.unity.standardassets.Runtime', 'UniTask', 'ZString', 'UnityEngine.JSONSerializeModule', 'System.Xml',
    'Unity.Mathematics', '0Harmony')
$cecil = Join-Path $managed "Trivial.Mono.Cecil.dll"
[void][Reflection.Assembly]::LoadFile($cecil)
$use = @{}
foreach ($n in $gameRefs) {
    $use[$n] = $true
    $p = Join-Path $managed "$n.dll"
    if (-not (Test-Path $p)) { continue }
    try {
        $a = [Trivial.Mono.Cecil.AssemblyDefinition]::ReadAssembly($p)
        foreach ($r in $a.MainModule.AssemblyReferences) { $use[$r.Name] = $true } # (one level: what they reference)
    } catch {}
}
$refs = New-Object 'System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]'
foreach ($d in Get-ChildItem $managed -Filter *.dll) {
    if (-not $use.ContainsKey($d.BaseName)) { continue }
    try { $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($d.FullName)) } catch {}
}
$copts = New-Object Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$comp = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create("modcheck", $trees, $refs, $copts)
$ms = New-Object IO.MemoryStream
$result = $comp.Emit($ms)
$diags = $result.Diagnostics | Where-Object { $_.Severity -ge [Microsoft.CodeAnalysis.DiagnosticSeverity]::Warning -and $_.Id -notmatch '^CS(1701|1702|0618)$' }
foreach ($d in $diags) { $d.ToString() }

# The game checks a mod's cached DLL (LocalLow\...\UBOAT\Temp) against the manifest's permissions
# every launch after the first (UBOAT.Game.Core.Mods.Mod.SetupSecurity / LoadAssembly) and silently
# skips the mod if it references a denied namespace. Denied unless the manifest asks for:
#   IO -> System.IO.*; Reflection -> System.Reflection.*, System.Diagnostics.*; Net -> System.Net.*;
#   NativeAccess -> System.Runtime.InteropServices.*
# and, whatever the permissions (the game's RoslynCSharpSettings asset, in resources.assets), the type
# System.AppDomain and the members UnityEngine.Application.Quit and UnityEngine.Object.Instantiate.
# Members match by type and name only, so every overload of Instantiate is refused.
$deniedTypes = @('System.AppDomain')
$deniedMembers = @('UnityEngine.Application.Quit', 'UnityEngine.Object.Instantiate')
$securityFailed = $false
$manifestPath = Join-Path (Split-Path $Source -Parent) "Manifest.json"
if ($result.Success -and (Test-Path $manifestPath)) {
    $perms = @((Get-Content $manifestPath -Raw | ConvertFrom-Json).permissions)
    $denied = @()
    if ($perms -notcontains 'IO') { $denied += 'System.IO' }
    if ($perms -notcontains 'Reflection') { $denied += 'System.Reflection', 'System.Diagnostics' }
    if ($perms -notcontains 'Net') { $denied += 'System.Net' }
    if ($perms -notcontains 'NativeAccess') { $denied += 'System.Runtime.InteropServices' }
    $ms.Position = 0
    $mod = [Trivial.Mono.Cecil.ModuleDefinition]::ReadModule($ms)
    $hits = @{}
    $check = {
        param($t, $what)
        while ($t.IsNested) { $t = $t.DeclaringType }
        if ($t.FullName -eq 'System.Diagnostics.DebuggableAttribute') { return } # the compiler's own, in every mod
        foreach ($ns in $denied) {
            if ($t.Namespace -eq $ns -or $t.Namespace.StartsWith($ns + '.')) { $hits[$what] = "the manifest's permissions (" + ($perms -join ', ') + ")" }
        }
        if ($deniedTypes -contains $t.FullName) { $hits[$what] = "the game, whatever the permissions" }
    }
    foreach ($t in $mod.GetTypeReferences()) { & $check $t $t.FullName }
    foreach ($r in $mod.GetMemberReferences()) {
        & $check $r.DeclaringType $r.FullName
        $name = $r.Name -replace '^(get_|set_)', ''
        if ($deniedMembers -contains ($r.DeclaringType.FullName + '.' + $name)) { $hits[$r.FullName] = "the game, whatever the permissions" }
    }
    foreach ($h in ($hits.Keys | Sort-Object)) { "denied by " + $hits[$h] + ": $h" }
    $securityFailed = $hits.Count -gt 0
}
"{0} files, {1} errors, {2} warnings -> {3}" -f $files.Count, @($diags | ? { $_.Severity -eq 'Error' }).Count, @($diags | ? { $_.Severity -eq 'Warning' }).Count, $(if ($result.Success -and -not $securityFailed) { "OK" } else { "FAILED" })
