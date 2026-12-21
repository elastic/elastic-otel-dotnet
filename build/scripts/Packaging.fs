// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information


module Packaging

open System
open System.IO
open System.IO.Compression
open System.Net.Http
open Argu
open BuildInformation
open CommandLine
open Octokit
open Proc.Fs

///
/// This module is hard to read, with so many file manipulations it's kinda hard to avoid.
///
/// Packaging ultimately ensures artifacts are available under .artifacts/elastic-distribution/{version}
///
/// - Download release assets from: github.com/open-telemetry/opentelemetry-dotnet-instrumentation/{version}
///     - cached under .artifacts/otel-distribution/{version}, only downloaded again if an asset is missing
/// - Staging copies are created in the `otel-distribution`, renaming `opentelemetry-` to `staging-`
///     - these copies are used to do mutations and removed afterward
/// - Zip mutations
///     - Ensure we package our plugin dll and related files under net/netfx inside the staging zips.
///     - Ensure we rename `instrument.sh` to `_instrument.sh` inside the scripts
///     - Include our wrapping `instrument.sh` as the new main entry script.
/// - Move mutated staging zips `.artifacts/elastic-distribution/{version}` renaming `stage-` to `elastic-`.
/// 

let private otelAutoVersion = Software.OpenTelemetryAutoInstrumentationVersion;

let private downloadFolder = Path.Combine(".artifacts", "otel-distribution", otelAutoVersion.AsString) |> Directory.CreateDirectory
let private distroFolder = Path.Combine(".artifacts", "elastic-distribution") |> Directory.CreateDirectory

let private fileInfo (directory: DirectoryInfo) file = Path.Combine(directory.FullName, file) |> FileInfo
let private downloadFileInfo (file: string) = fileInfo downloadFolder file
let private downloadAsset (asset: ReleaseAsset) = fileInfo downloadFolder asset.Name

let private _stage (s: string) = s.Replace("opentelemetry", "stage").Replace("otel", "stage").Replace("OpenTelemetry", "stage")
let private stageFile (file: FileInfo) = fileInfo downloadFolder (file.Name |> _stage)
let private stageAsset (asset: ReleaseAsset) = fileInfo downloadFolder (asset.Name |> _stage)

let private _distro (s: string) = (s |> _stage).Replace("stage", "elastic")
let private distroFile (file: FileInfo) = fileInfo distroFolder (file.Name |> _distro)
let private distroAsset (asset: ReleaseAsset) = fileInfo distroFolder (asset.Name |> _distro)

let pluginFiles tfm =
    ["dll"; "pdb"; "xml"]
    |> List.map(fun e -> $"Elastic.OpenTelemetry.AutoInstrumentation.%s{e}")
    |> List.map(fun f -> Path.Combine(".artifacts", "bin", "Elastic.OpenTelemetry.AutoInstrumentation", $"release_{tfm}", "", f))
    |> List.map(fun f -> FileInfo(f))

/// Additional files needed for OpAmp abstractions layer (.NET 10+ only)
let opAmpAbstractionsFiles tfm =
    if tfm = "net10.0" then
        ["dll"; "pdb"]
        |> List.map(fun e -> $"Elastic.OpenTelemetry.OpAmp.Abstractions.%s{e}")
        |> List.map(fun f -> Path.Combine(".artifacts", "bin", "Elastic.OpenTelemetry.OpAmp.Abstractions", $"release_{tfm}", "", f))
        |> List.map(fun f -> FileInfo(f))
    else
        []

/// Additional files needed for OpAmp client implementation (.NET 10+ only)
let opAmpFiles tfm =
    if tfm = "net10.0" then
        ["dll"; "pdb"; "deps.json"]
        |> List.map(fun e -> $"Elastic.OpenTelemetry.OpAmp.%s{e}")
        |> List.map(fun f -> Path.Combine(".artifacts", "bin", "Elastic.OpenTelemetry.OpAmp", $"release_{tfm}", "", f))
        |> List.map(fun f -> FileInfo(f))
    else
        []

/// OpenTelemetry.OpAmp.Client and its dependencies (needed for ALC loading on net10.0)
/// Note: Google.Protobuf is intentionally omitted — the OTel base distribution now ships it in net/ and netfx/.
/// Note: net462 is intentionally omitted too — the OTel base distribution now ships OpenTelemetry.OpAmp.Client.dll
/// flat under netfx/ (byte-identical to ours), which is exactly where the net462 direct-load path probes.
/// Injecting our own copy there produces a duplicate zip entry that breaks ZipFile extraction.
/// The net10.0 ALC path still needs the client flat under net/ because upstream ships it under net/net10.0/ TFM
/// subfolders, which the AssemblyDependencyResolver (driven by Elastic.OpenTelemetry.OpAmp.deps.json) does not probe.
/// validateRedistributableContents verifies both remain present after packaging.
// TODO: Investigate whether OpenTelemetry.OpAmp.Client 0.11+ intentionally stopped shipping a pdb in its package.
// Only the dll is staged for now; previously a missing pdb produced a warning on every redistribute run.
let opAmpDependencyFiles tfm =
    if tfm = "net10.0" then
        [
            "OpenTelemetry.OpAmp.Client"
        ]
        |> List.collect(fun pkg ->
            ["dll"]
            |> List.map(fun e ->
                let pkgPath = Path.Combine(".artifacts", "bin", "Elastic.OpenTelemetry.OpAmp", $"release_{tfm}", "")
                Path.Combine(pkgPath, $"%s{pkg}.%s{e}")
            )
        )
        |> List.map(fun f -> FileInfo(f))
    else
        []

let downloadArtifacts (_:ParseResults<Build>) =
    let client = GitHubClient(ProductHeaderValue "Elastic.OpenTelemetry")
    let token = Environment.GetEnvironmentVariable "GITHUB_TOKEN"
    if not(String.IsNullOrWhiteSpace(token)) then 
        printfn "using GITHUB_TOKEN";
        let tokenAuth = Credentials(token); 
        client.Credentials <- tokenAuth
    
    let assets =
        async {
            let! release = client.Repository.Release.Get("open-telemetry", 
                "opentelemetry-dotnet-instrumentation", $"v{otelAutoVersion.AsString}") |> Async.AwaitTask;
            Console.WriteLine $"Release %s{release.Name} has %i{release.Assets.Count} assets";
            return release.Assets
                |> Seq.map (fun asset -> asset, downloadAsset asset)
                |> Seq.toList
        } |> Async.RunSynchronously
    
    async {
        use httpClient = new HttpClient()
        assets
        |> Seq.filter (fun (_, f) -> not f.Exists)
        |> Seq.iter (fun (asset, f) ->
            async {
                Console.WriteLine $"Retrieving {asset.Name}";
                let! fileData = httpClient.GetByteArrayAsync asset.BrowserDownloadUrl |> Async.AwaitTask
                Console.WriteLine $"Saving %i{fileData.Length} bytes to {f.FullName}"
                File.WriteAllBytes(f.FullName, fileData)
                f.Refresh()
            } |> Async.RunSynchronously
        )
    } |> Async.RunSynchronously
    assets

let injectPluginFiles (asset: ReleaseAsset) (stagedZip: FileInfo) tfm target  =
    use zipArchive = ZipFile.Open(stagedZip.FullName, ZipArchiveMode.Update)

    // Inject main plugin files
    // Use forward slashes for zip entry paths (zip standard) — Path.Combine uses backslashes on Windows
    pluginFiles tfm  |> List.iter(fun f ->
        printfn $"Staging zip: %s{stagedZip.Name}, Adding: %s{f.Name} (%s{tfm}) to %s{target}"
        zipArchive.CreateEntryFromFile(f.FullName, $"{target}/{f.Name}") |> ignore
    )

    // Inject OpAmp abstractions files (.NET 10+ only)
    opAmpAbstractionsFiles tfm |> List.iter(fun f ->
        if f.Exists then
            printfn $"Staging zip: %s{stagedZip.Name}, Adding OpAmp abstraction: %s{f.Name} (%s{tfm}) to %s{target}"
            zipArchive.CreateEntryFromFile(f.FullName, $"{target}/{f.Name}") |> ignore
        else
            printfn $"Warning: OpAmp abstraction file not found: %s{f.FullName}"
    )

    // Inject OpAmp implementation files (.NET 10+ only)
    opAmpFiles tfm |> List.iter(fun f ->
        if f.Exists then
            printfn $"Staging zip: %s{stagedZip.Name}, Adding OpAmp: %s{f.Name} (%s{tfm}) to %s{target}"
            zipArchive.CreateEntryFromFile(f.FullName, $"{target}/{f.Name}") |> ignore
        else
            printfn $"Warning: OpAmp file not found: %s{f.FullName}"
    )

    // Inject OpAmp dependency files (OpenTelemetry.OpAmp.Client)
    opAmpDependencyFiles tfm |> List.iter(fun f ->
        if f.Exists then
            printfn $"Staging zip: %s{stagedZip.Name}, Adding OpAmp dependency: %s{f.Name} (%s{tfm}) to %s{target}"
            zipArchive.CreateEntryFromFile(f.FullName, $"{target}/{f.Name}") |> ignore
        else
            printfn $"Warning: OpAmp dependency file not found: %s{f.FullName}"
    )

let injectPluginScripts (stagedZip: FileInfo) (otelScript: FileInfo) (script: FileInfo) = 
    use zipArchive = ZipFile.Open(stagedZip.FullName, ZipArchiveMode.Update)
    
    printfn $"Staging : %s{stagedZip.Name}, Adding: %s{otelScript.Name}"
    zipArchive.CreateEntryFromFile(otelScript.FullName, otelScript.Name) |> ignore
    
    printfn $"Staging : %s{stagedZip.Name}, Adding: %s{script.FullName}"
    let entry = zipArchive.Entries |> Seq.find(fun e -> e.Name = "instrument.sh")
    entry.Delete()
    
    zipArchive.CreateEntryFromFile(script.FullName, script.Name) |> ignore

let stageInstrumentationScript (stagedZips:List<ReleaseAsset * FileInfo>) =
    let openTelemetryVersion = downloadFileInfo "opentelemetry-instrument.sh"
    let stageVersion = downloadFileInfo "_instrument.sh"
    let stageScript =
        match stageVersion.Exists with
        | true -> stageVersion
        | _ -> 
            let instrumentShZip =
                stagedZips
                |> List.map(fun (_, p) -> p)
                |> List.find (fun p -> not <| p.Name.EndsWith "-windows.zip")
            use zipArchive = ZipFile.Open(instrumentShZip.FullName, ZipArchiveMode.Read)
            let shArchive = zipArchive.Entries |> Seq.find(fun e -> e.Name = "instrument.sh")
            shArchive.ExtractToFile openTelemetryVersion.FullName
            openTelemetryVersion.Refresh()
            openTelemetryVersion.MoveTo stageVersion.FullName
            stageVersion.Refresh()
            stageVersion
        
    let wrapperScript = downloadFileInfo "instrument.sh"
    let copyScript = Path.Combine("src", "Elastic.OpenTelemetry.AutoInstrumentation", "instrument.sh") |> FileInfo
    let script = copyScript.CopyTo(wrapperScript.FullName, true)
    (stageScript, script)

/// Replaces text in an upstream installer script. Fails the build when the upstream script no longer contains the
/// text, so an upstream change cannot silently ship an installer that still points at upstream or at the wrong release.
let private replaceInScript (script: string) (oldValue: string) (newValue: string) (contents: string) =
    if not (contents.Contains oldValue) then
        failwithf $"'%s{script}' no longer contains '%s{oldValue}'. The upstream script has changed; update Packaging.fs to match."
    contents.Replace(oldValue, newValue)

/// The upstream installers default to upstream's release tag (for example v1.20.0) and only accept v-prefixed
/// versions. EDOT release tags carry no 'v' prefix (for example 1.8.0), so the installers must default to that tag
/// and accept that format, or every download is from a tag that does not exist.
let private upstreamReleaseTag () = "v" + Software.OpenTelemetryAutoInstrumentationVersion.AsString
let private elasticReleaseTag () = Software.Version.Normalize()

let stageInstallationBashScript () =
    let installScript = downloadFileInfo "otel-dotnet-auto-install.sh"
    let staged = installScript.CopyTo ((stageFile installScript).FullName, true)
    let replace = replaceInScript installScript.Name
    let contents =
        File.ReadAllText staged.FullName
        |> replace "open-telemetry/opentelemetry-dotnet-instrumentation" "elastic/elastic-otel-dotnet"
        |> replace "opentelemetry-dotnet-instrumentation" "elastic-dotnet-instrumentation"
        |> replace $"VERSION=\"%s{upstreamReleaseTag ()}\"" $"VERSION=\"%s{elasticReleaseTag ()}\""
        |> replace "grep -Eq '^v(0|" "grep -Eq '^(0|"
        |> replace "vMAJOR" "MAJOR"
        |> replace "(for example, v1.17.0-beta.1)" "(for example, 1.0.0-beta.1)"
        // EDOT releases do not yet use immutable GitHub releases. Do not require
        // consumers to install the GitHub CLI while release verification is unavailable.
        |> replace "SKIP_RELEASE_VERIFICATION:-false" "SKIP_RELEASE_VERIFICATION:-true"

    let elasticInstall = distroFile installScript
    File.WriteAllText(elasticInstall.FullName, contents)

    if not (OperatingSystem.IsWindows()) then
        let permissions =
            UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
            ||| UnixFileMode.GroupRead ||| UnixFileMode.GroupWrite ||| UnixFileMode.GroupExecute
            ||| UnixFileMode.OtherRead ||| UnixFileMode.OtherWrite ||| UnixFileMode.OtherExecute
        File.SetUnixFileMode(elasticInstall.FullName, permissions);

let stageInstallationPsScript () =
    let installScript = downloadFileInfo "OpenTelemetry.DotNet.Auto.psm1"
    let staged = installScript.CopyTo ((stageFile installScript).FullName, true)
   
    let replace = replaceInScript installScript.Name
    let envMarker = "\"OTEL_DOTNET_AUTO_HOME\"               = $OTEL_DOTNET_AUTO_HOME;"
    let contents =
        File.ReadAllText staged.FullName
        |> replace "open-telemetry/opentelemetry-dotnet-instrumentation" "elastic/elastic-otel-dotnet"
        |> replace "opentelemetry-dotnet-instrumentation" "elastic-dotnet-instrumentation"
        |> replace "OpenTelemetry .NET Automatic Instrumentation" "Elastic Distribution of OpenTelemetry (EDOT) .NET"
        |> replace "OpenTelemetry.DotNet.Auto" "Elastic.OpenTelemetry.DotNet"
        // Update-OpenTelemetryCore unloads the module by name with different casing, which the rename above misses.
        |> replace "Remove-Module OpenTelemetry.Dotnet.Auto" "Remove-Module Elastic.OpenTelemetry.DotNet"
        // Keep the Windows module aligned with the Bash installer above.
        |> replace "[switch]$SkipReleaseVerification" "[switch]$SkipReleaseVerification = $true"
        |> replace envMarker
               ([
                   envMarker
                   "#Elastic Distribution"
                   "\"OTEL_DOTNET_AUTO_PLUGINS\"            = \"Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation\""
                ]
                |> String.concat "\r\n        ")
        |> replace $"$version = \"%s{upstreamReleaseTag ()}\"" $"$version = \"%s{elasticReleaseTag ()}\""
        |> replace "$semanticVersionPattern = '^v(0|" "$semanticVersionPattern = '^(0|"
        // Update-OpenTelemetryCore compares the newest release tag (no prefix) with the installed version, which the
        // module reports with a 'v' prefix, so pre-release ranking must accept both forms.
        |> replace """-match "^v\d+\.\d+\.\d+?""" """-match "^v?\d+\.\d+\.\d+?"""
        // The upstream module reports the installed version from upstream's assembly, which in EDOT carries
        // upstream's version (for example 1.20.0), not the EDOT release. Update-OpenTelemetryCore compares it with
        // the newest EDOT release tag, so report the version of the EDOT plugin from the same folder instead.
        |> replace "Get-AssemblyDllFileVersion 'OpenTelemetry.AutoInstrumentation.dll'"
                   "Get-AssemblyDllFileVersion 'Elastic.OpenTelemetry.AutoInstrumentation.dll'"
    let elasticInstall = distroFile installScript
    //ensure we write our new module name
    File.WriteAllText(elasticInstall.FullName.Replace("elastic.DotNet.Auto", "Elastic.OpenTelemetry.DotNet"), contents);

/// moves artifacts from open-distribution to elastic-distribution and renames them to `staged-dotnet-instrumentation*`.
/// staged meaning we haven't injected our opentelemetry dll into the zip yet,
let stageArtifacts (assets:List<ReleaseAsset * FileInfo>) =
    let stagedZips =
        assets
        |> List.filter(fun (a, _) -> a.Name.EndsWith ".zip")
        |> List.filter(fun (a, _) -> not <| a.Name.EndsWith "nuget-packages.zip")
        |> List.map(fun (z, f) ->
            let stage = stageAsset z
            z, f.CopyTo(stage.FullName, true)
        )
    
    let otelScript, wrapperScript = stageInstrumentationScript stagedZips
    printfn $"Staged (%s{wrapperScript.Name}) calling into (%s{otelScript.Name} for repackaging)"
        
    stagedZips |> List.iter (fun (asset, path) ->
        
        // We inject net10.0 as the minimum supported .NET TFM. The upstream distribution (1.20.0+) supports
        // .NET 10, .NET 11 and .NET Framework, with TFM-specific dependencies under net/net10.0 and net/net11.0.
        // Previously we used netstandard2.1, but this causes issues with adding a handler for the HttpClient
        // used for OTLP export as the SDK prefers the `Send` rather than `SendAsync` method which is only available in net8.0+ TFM
        // Whe using netstandard2.1 there is no handler code to run so the default user agent is sent.
        injectPluginFiles asset path "net10.0" "net"
        if asset.Name.EndsWith "-windows.zip" then
            injectPluginFiles asset path "net462" "netfx"
            
        injectPluginScripts path otelScript wrapperScript
        
        let distro = distroAsset asset
        path.MoveTo(distro.FullName, true)
        distro.Refresh()
        
        printfn $"Moved staging to: %s{distro.FullName}"
    )
    stagedZips

/// Validates that each redistributable zip contains the expected files.
/// Called after stageArtifacts to catch missing or unexpected files before release.
let validateRedistributableContents () =
    let distroFiles =
        distroFolder.GetFiles("*.zip")
        |> Array.toList

    let requiredInNet = [
        "Elastic.OpenTelemetry.AutoInstrumentation.dll"
        "Elastic.OpenTelemetry.OpAmp.Abstractions.dll"
        "Elastic.OpenTelemetry.OpAmp.dll"
        "Elastic.OpenTelemetry.OpAmp.deps.json"
        "OpenTelemetry.OpAmp.Client.dll"
        "Google.Protobuf.dll"
    ]
    let requiredInNetfx = [
        "Elastic.OpenTelemetry.AutoInstrumentation.dll"
        "OpenTelemetry.OpAmp.Client.dll"
        "Google.Protobuf.dll"
    ]
    let forbiddenInNetfx = [
        "Elastic.OpenTelemetry.OpAmp.dll"
        "Elastic.OpenTelemetry.OpAmp.Abstractions.dll"
        "Elastic.OpenTelemetry.OpAmp.deps.json"
    ]

    let mutable errors = []

    distroFiles |> List.iter (fun zip ->
        use zipArchive = ZipFile.Open(zip.FullName, ZipArchiveMode.Read)
        let entryNames = zipArchive.Entries |> Seq.map(fun e -> e.FullName) |> Seq.toList

        let isWindows = zip.Name.EndsWith "-windows.zip"

        // Validate net/ folder — use forward slashes to match zip entry standard
        requiredInNet |> List.iter (fun required ->
            let entryPath = $"net/{required}"
            if not (entryNames |> List.exists (fun e -> e = entryPath)) then
                errors <- $"MISSING in {zip.Name}: net/{required}" :: errors
        )

        // Validate netfx/ folder (Windows zips only)
        if isWindows then
            requiredInNetfx |> List.iter (fun required ->
                let entryPath = $"netfx/{required}"
                if not (entryNames |> List.exists (fun e -> e = entryPath)) then
                    errors <- $"MISSING in {zip.Name}: netfx/{required}" :: errors
            )
            forbiddenInNetfx |> List.iter (fun forbidden ->
                let entryPath = $"netfx/{forbidden}"
                if entryNames |> List.exists (fun e -> e = entryPath) then
                    errors <- $"UNEXPECTED in {zip.Name}: netfx/{forbidden} (should be compiled into AutoInstrumentation.dll)" :: errors
            )
    )

    if not errors.IsEmpty then
        let errorMsg = errors |> List.rev |> String.concat "\n  "
        failwithf $"Redistributable validation failed:\n  %s{errorMsg}"
    else
        printfn "Redistributable validation passed: all expected files present in %d zips" distroFiles.Length

let redistribute (arguments:ParseResults<Build>) =
    // Clean distro folder to ensure validation only sees current-run artifacts
    if Directory.Exists(distroFolder.FullName) then
        Directory.Delete(distroFolder.FullName, true)
    Directory.CreateDirectory(distroFolder.FullName) |> ignore

    // We build net10.0 as the minimum supported TFM version - See above for details
    exec { run "dotnet" "build" "src/Elastic.OpenTelemetry.AutoInstrumentation/Elastic.OpenTelemetry.AutoInstrumentation.csproj" "-f" "net10.0" "-c" "release" "-p:BuildingForZipDistribution=true" }
    exec { run "dotnet" "build" "src/Elastic.OpenTelemetry.AutoInstrumentation/Elastic.OpenTelemetry.AutoInstrumentation.csproj" "-f" "net462" "-c" "release" "-p:BuildingForZipDistribution=true" }
    // Build OpAmp project with CopyLocalLockFileAssemblies to ensure Google.Protobuf and OpenTelemetry.OpAmp.Client DLLs
    // are copied to the output directory for inclusion in the redistributable
    exec { run "dotnet" "build" "src/Elastic.OpenTelemetry.OpAmp/Elastic.OpenTelemetry.OpAmp.csproj" "-f" "net10.0" "-c" "release" "-p:CopyLocalLockFileAssemblies=true" }
    exec { run "dotnet" "build" "src/Elastic.OpenTelemetry.OpAmp/Elastic.OpenTelemetry.OpAmp.csproj" "-f" "net462" "-c" "release" "-p:CopyLocalLockFileAssemblies=true" }
    let assets = downloadArtifacts arguments
    printfn ""
    assets |> List.iter (fun (asset, path) ->
        printfn "Asset: %s" asset.Name
    )
    stageInstallationBashScript()
    stageInstallationPsScript()
    let staged = stageArtifacts assets
    validateRedistributableContents()
    ignore()
