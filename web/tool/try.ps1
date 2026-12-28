# Tries the way to production with real native builds, on Windows PowerShell 5.1.
# Run web/pack.sh first. AGNI_HERE may name a folder with an unreleased agni.dll.
# The symbolic link check needs Developer Mode or permission to create links.
#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$top = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$passed = 0
$failed = 0
$running = @{}
$buildJobs = @()
$before = @{}

function Set-Env($name, $value) {
    if (!$before.ContainsKey($name)) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }
    [Environment]::SetEnvironmentVariable($name, $value)
}

function Check($ok, $name, $detail = '') {
    if ($ok) {
        $script:passed++
        Write-Host "pass  $name"
    } else {
        $script:failed++
        Write-Host "FAIL  $name"
        if ($detail) { Write-Host ($detail -creplace '(?m)^(Key of [^:]+: ).*', '$1...') }
    }
}

function New-Folder($path) {
    $folder = [IO.Directory]::CreateDirectory($path)
    if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "The work folder is a link: $path" }
    $folder.FullName
}

function Start-Run($file, $line, $folder, $search = $env:PATH, [switch]$console, [switch]$noRoot, [switch]$build) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $runner
    $start.WorkingDirectory = $folder
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.EnvironmentVariables['PATH'] = $search
    $start.EnvironmentVariables['AGNI_TRY_TARGET'] = $file
    $start.EnvironmentVariables['AGNI_TRY_ARGS'] = $line
    $start.EnvironmentVariables.Remove('AGNI_TRY_CONSOLE')
    if ($console) { $start.EnvironmentVariables['AGNI_TRY_CONSOLE'] = '1' }
    $start.EnvironmentVariables.Remove('AGNI_TRY_BUILD')
    if ($build) { $start.EnvironmentVariables['AGNI_TRY_BUILD'] = $dotnet }
    if ($noRoot) {
        foreach ($name in @($start.EnvironmentVariables.Keys)) {
            if ($name -like 'DOTNET_ROOT*') { $start.EnvironmentVariables.Remove($name) }
        }
    }

    $run = [TryCapture]::new($start)
    $running[$run.Process.Id] = $run
    $run.Read()
    $run
}

function Finish-Run($run, $seconds) {
    $process = $run.Process
    $detail = ''
    if (!$process.WaitForExit($seconds * 1000)) {
        $detail = "Timed out after $seconds s (PID $($process.Id)). "
        $detail += $run.Job.Left() + [Environment]::NewLine
        End-Run $run
    } elseif ($process.ExitCode -eq 125) {
        $run.Job.Stop()
    }
    if (!$run.Drained()) {
        $detail += "Output did not close (PID $($process.Id)). " + $run.Job.Left() + [Environment]::NewLine
    }
    if (!$detail -and $process.ExitCode -ne 125 -and $run.Kept()) {
        $script:buildJobs += $run.Job
    } else {
        $run.Job.Stop()
        $run.Job.Dispose()
    }
    $code = if ($detail) { -1 } else { $process.ExitCode }
    $result = @{ Code = $code; Text = $detail + $run.Screen() }
    $running.Remove($process.Id)
    $process.Dispose()
    $result
}

function End-Run($run) {
    $process = $run.Process
    $run.Job.Stop()
    if ($process.HasExited) { return }
    $number = $process.Id
    try {
        $kill = & $taskkill /PID $number /T /F 2>&1
    } catch {
        $kill = "$_"
    }
    if (!$process.WaitForExit(5000)) { $process.Kill() }
    if (!$process.WaitForExit(5000)) { throw "Could not end PID $number. $kill" }
}

function Invoke-Run($file, $line, $folder, $search = $env:PATH, $seconds = 900, $packet = $null, [switch]$build) {
    $run = Start-Run $file $line $folder $search -build:$build
    if ($null -ne $packet) {
        $run.Process.StandardInput.BaseStream.Write($packet, 0, $packet.Length)
    }
    $run.Process.StandardInput.Close()
    Finish-Run $run $seconds
}

function Wait-Site($run) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $answer = @{ Code = -1; Text = 'No HTTP reply.' }
    while (!$run.Process.HasExited -and $clock.Elapsed.TotalSeconds -lt 20) {
        $key = [regex]::Match($run.Screen(), '(?m)^Key of ann: (\S+)')
        if ($key.Success) {
            $answer = Invoke-Run $curl ($http + ' -o NUL -w "%{http_code}" ' + "$url/hello") $runFolder -seconds 5
            if ($answer.Code -eq 0 -and $answer.Text.Trim() -ceq '200') { return $key.Groups[1].Value }
        }
        Start-Sleep -Milliseconds 50
    }
    Write-Host "Opening /hello returned curl exit code $($answer.Code): $($answer.Text)"
    ''
}

function Test-LiveSite {
    $url = 'http://localhost:5182'
    $http = '--disable --ipv4 --noproxy "*" --silent --show-error --max-time 2'
    $port = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5182)
    try {
        $port.ExclusiveAddressUse = $true
        $port.Start()
    } catch {
        Check $false 'could not open port 5182. Free the port and run the website checks again.' "$_"
        return
    } finally {
        $port.Stop()
    }
    $clock.Restart()
    $server = Start-Run $main '' $evil $evilPath -console -noRoot
    $key = Wait-Site $server
    Check ($key.Length -gt 0) 'it answers' ($server.Screen())
    Write-Host "start until the first answer: $($clock.ElapsedMilliseconds) ms"
    $server.Process.StandardInput.Close()
    $firstStop = Finish-Run $server 55

    $clock.Restart()
    $server = Start-Run $main '' $evil $evilPath -console
    $key = Wait-Site $server
    Check ($key.Length -gt 0) 'it answers after a second start' ($server.Screen())
    Write-Host "second start until the first answer: $($clock.ElapsedMilliseconds) ms"

    $note = Join-Path $runFolder 'note.json'
    [IO.File]::WriteAllText($note, '{"title":"a","count":3}', $utf8)
    $answer = if ($key) {
        $line = '{0} --config - -H "Content-Type: application/json" --data-binary "@{1}" {2}/echo' -f $http, $note, $url
        $header = $utf8.GetBytes(('header = "Authorization: Bearer {0}"' -f $key) + [char]10)
        Invoke-Run $curl $line $runFolder -seconds 5 -packet $header
    } else { @{ Code = -1; Text = 'The website did not print a key for ann.' } }
    $ok = $answer.Code -eq 0 -and $answer.Text -ceq '{"title":"a","count":3}'
    Check $ok 'a signed-in person can send data' "Expected the posted JSON (curl exit code $($answer.Code)). $($answer.Text)"
    [IO.File]::WriteAllText($note, '{}', $utf8)
    $line = '{0} -o NUL -w "%{{http_code}}" -H "Content-Type: application/json" --data-binary "@{1}" {2}/echo' -f $http, $note, $url
    $answer = if ($key) { Invoke-Run $curl $line $runFolder -seconds 5 }
    else { @{ Code = -1; Text = 'The website did not open.' } }
    $ok = $answer.Code -eq 0 -and $answer.Text.Trim() -ceq '401'
    Check $ok 'a stranger cannot' "Expected HTTP 401 (curl exit code $($answer.Code)). $($answer.Text)"

    Start-Sleep -Seconds 1
    try {
        $programs = @(Site-Processes $server.Process.Id)
        Write-Host "programs running: $($programs.Count)"
        $total = 0
        foreach ($program in $programs) {
            $memory = [long]$program.WorkingSetSize
            $total += $memory
            Write-Host "  $($program.Name): $([int][Math]::Floor($memory / 1MB)) MB"
        }
        Write-Host "  together: $([int][Math]::Floor($total / 1MB)) MB"
    } catch {
        Write-Host "Could not measure the working sets: $_"
    }
    Check (!(Test-Path -LiteralPath $mark)) 'the false programs were not run' "Decoy marker: $mark"
    $server.Process.StandardInput.Close()
    $answer = Finish-Run $server 55
    $ok = $key.Length -gt 0 -and $firstStop.Code -eq 0 -and $answer.Code -eq 0
    Check $ok 'everything ends with the program' "First stop (exit code $($firstStop.Code)): $($firstStop.Text). Second stop (exit code $($answer.Code)): $($answer.Text)"
}

function Temp-Left {
    @(Get-ChildItem -LiteralPath $tmp -Force -Name | Where-Object { $_ -match 'agniweb|agni-' }) -join ', '
}

function Bin-Files {
    if (Test-Path -LiteralPath $bin) {
        @(Get-ChildItem -LiteralPath $bin -Force -Name | Sort-Object) -join ' '
    }
}

function Refuse($want, $name) {
    $answer = Invoke-Run $main '' $evil $evilPath -seconds 20
    $ok = $answer.Code -gt 0 -and $answer.Code -lt 128 -and $answer.Code -ne 125 -and
        $answer.Text.Contains($want) -and !(Test-Path -LiteralPath $mark)
    Check $ok $name "Expected '$want' and no decoy marker (exit code $($answer.Code)). $($answer.Text)"
}

function Order($json, $want, $name) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $packet = [BitConverter]::GetBytes([int]$bytes.Length) + $bytes
    $answer = Invoke-Run $front '' $evil $evilPath -seconds 20 -packet ([byte[]]$packet)
    $ok = $answer.Code -eq 1 -and $answer.Text.Contains($want)
    Check $ok $name "Expected '$want' (exit code $($answer.Code)). $($answer.Text)"
}

function Lacks($search, $want, $name) {
    $answer = Invoke-Run $web 'build main.agni' $site $search -seconds 20 -build
    $ok = $answer.Code -eq 1 -and $answer.Text.Contains($want) -and !(Test-Path -LiteralPath $bin)
    Check $ok $name "Expected '$want' and no bin (exit code $($answer.Code)). $($answer.Text)"
}

function Site-Processes($parent) {
    foreach ($child in (Get-WmiObject Win32_Process -Filter "ParentProcessId=$parent")) {
        if ($child.ExecutablePath -eq $main -or $child.ExecutablePath -eq $front) {
            $child
            Site-Processes $child.ProcessId
        }
    }
}

try {
    if ($env:OS -ne 'Windows_NT') { throw 'Run this script on Windows.' }
    $feed = Join-Path $top 'web\feed'
    if (!(Test-Path -LiteralPath (Join-Path $feed 'Agni.Web.Tool.0.3.0.nupkg'))) {
        throw 'Run web/pack.sh first.'
    }

    $dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
    $curl = (Get-Command curl.exe -CommandType Application | Select-Object -First 1).Source
    $system = [Environment]::SystemDirectory
    $taskkill = Join-Path $system 'taskkill.exe'
    $basePath = "$system;$env:SystemRoot"
    $agniHere = if ($env:AGNI_HERE) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($env:AGNI_HERE) }

    $artifacts = New-Folder (Join-Path $top 'artifacts')
    $tries = New-Folder (Join-Path $artifacts 'try')
    $work = New-Folder (Join-Path $tries ([guid]::NewGuid().ToString('N').Substring(0, 8)))
    Write-Host "Work folder: $work"
    $homeDir = New-Folder (Join-Path $work 'home')
    $tmp = New-Folder (Join-Path $work 'tmp')
    $tools = New-Folder (Join-Path $work 'tools')
    $site = New-Folder (Join-Path $work 'site')
    $evil = New-Folder (Join-Path $work 'evil')
    $moved = New-Folder (Join-Path $work 'moved')
    $runFolder = New-Folder (Join-Path $work 'run')
    $old = New-Folder (Join-Path $work 'old')
    $bin = Join-Path $site 'bin'
    $stage = Join-Path $site '.agniweb-stage'
    $main = Join-Path $moved 'main.exe'
    $front = Join-Path $moved 'agniweb-front.exe'
    $mark = Join-Path $evil 'was-run'
    $evilPath = "$evil;$basePath"

    foreach ($name in 'TEMP', 'TMP', 'TMPDIR') { Set-Env $name $tmp }
    foreach ($name in 'USERPROFILE', 'DOTNET_CLI_HOME', 'APPDATA', 'LOCALAPPDATA') { Set-Env $name $homeDir }
    Set-Env NUGET_PACKAGES (Join-Path $work 'packages')
    Set-Env NUGET_HTTP_CACHE_PATH (Join-Path $work 'http-cache')
    Set-Env NUGET_PLUGINS_CACHE_PATH (Join-Path $work 'plugin-cache')
    Set-Env NUGET_FALLBACK_PACKAGES $null
    Set-Env DOTNET_CLI_TELEMETRY_OPTOUT '1'
    Set-Env DOTNET_NOLOGO '1'
    Set-Env DOTNET_GENERATE_ASPNET_CERTIFICATE 'false'
    Set-Env DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE 'true'
    Set-Env MSBUILDDISABLENODEREUSE '1'
    Set-Env UseSharedCompilation 'false'
    Set-Env DOTNET_CLI_USE_MSBUILD_SERVER '0'
    Set-Env AGNIWEB_PLACE $null
    Set-Env AGNIWEB_WORD $null

    $runner = Join-Path $runFolder 'try-run.exe'
    $helper = @'
using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public sealed class TryCapture
{
    private readonly ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
    private readonly CountdownEvent drained = new CountdownEvent(2);
    private int outputDone, errorDone, markers;
    public readonly Process Process;
    public readonly RunJob Job;

    public TryCapture(ProcessStartInfo start)
    {
        Process = new Process { StartInfo = start };
        Job = new RunJob();
        try
        {
            start.EnvironmentVariables["AGNI_TRY_JOB"] = Job.Name;
            Process.OutputDataReceived += (sender, line) => Keep(line.Data, ref outputDone);
            Process.ErrorDataReceived += (sender, line) => Keep(line.Data, ref errorDone);
            Process.Start();
        }
        catch
        {
            Job.Dispose();
            Process.Dispose();
            throw;
        }
    }

    public void Read()
    {
        Process.BeginOutputReadLine();
        Process.BeginErrorReadLine();
    }

    private void Keep(string line, ref int done)
    {
        if (line == Job.Name)
            Interlocked.Increment(ref markers);
        if (line == null || line == Job.Name)
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
                drained.Signal();
        }
        else
        {
            lines.Enqueue(line);
        }
    }

    public string Screen() { return string.Join("\n", lines.ToArray()); }
    public bool Drained() { return drained.Wait(2000); }
    public bool Kept() { return markers == 2; }
}

public static class TryRun
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int number);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int number, IntPtr handle);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int show);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool ignore);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CreateSymbolicLink(string link, string target, int flags);

    public static void Link(string link, string target)
    {
        if (CreateSymbolicLink(link, target, 2))
            return;
        if (Marshal.GetLastWin32Error() == 87 && CreateSymbolicLink(link, target, 0))
            return;
        throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the test link. Check Developer Mode or the permission to create symbolic links.");
    }

    public static int Main(string[] args)
    {
        try
        {
            string folder = Path.GetDirectoryName(typeof(TryRun).Assembly.Location);
            string role = Path.GetFileName(folder);
            if (role == "evil")
            {
                File.WriteAllText(Path.Combine(folder, "was-run"), "A decoy was run.");
                return 1;
            }
            if (role == "old")
            {
                Console.WriteLine("1.9.0");
                return 0;
            }
            if (role == "tools")
            {
                string dll = Environment.GetEnvironmentVariable("AGNI_TRY_DLL");
                string dotnet = Environment.GetEnvironmentVariable("AGNI_TRY_DOTNET");
                string line = "\"" + dll + "\" " + string.Join(" ", args);
                using (Process cli = Process.Start(new ProcessStartInfo(dotnet, line) { UseShellExecute = false }))
                {
                    cli.WaitForExit();
                    return cli.ExitCode;
                }
            }
            using (RunJob job = RunJob.Join(Environment.GetEnvironmentVariable("AGNI_TRY_JOB")))
                return Run(job);
        }
        catch (Exception problem)
        {
            Console.Error.WriteLine(problem.Message);
            return 125;
        }
    }

    private static int Run(RunJob job)
    {
        string dotnet = Environment.GetEnvironmentVariable("AGNI_TRY_BUILD");
        Environment.SetEnvironmentVariable("AGNI_TRY_BUILD", null);
        Environment.SetEnvironmentVariable("AGNI_TRY_JOB", null);
        string file = Environment.GetEnvironmentVariable("AGNI_TRY_TARGET");
        string line = Environment.GetEnvironmentVariable("AGNI_TRY_ARGS");
        bool console = Environment.GetEnvironmentVariable("AGNI_TRY_CONSOLE") == "1";
        Environment.SetEnvironmentVariable("AGNI_TRY_TARGET", null);
        Environment.SetEnvironmentVariable("AGNI_TRY_ARGS", null);
        Environment.SetEnvironmentVariable("AGNI_TRY_CONSOLE", null);
        Stream input = Console.OpenStandardInput();
        if (console)
        {
            IntPtr output = GetStdHandle(-11);
            IntPtr error = GetStdHandle(-12);
            if (!AllocConsole() || !SetStdHandle(-11, output) || !SetStdHandle(-12, error) ||
                !SetConsoleCtrlHandler(IntPtr.Zero, false))
                throw new Win32Exception();
            ShowWindow(GetConsoleWindow(), 0);
        }

        ProcessStartInfo start = new ProcessStartInfo(file, line ?? "") {
            UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = !console
        };
        using (Process child = Process.Start(start))
        {
            if (console)
            {
                if (!SetConsoleCtrlHandler(IntPtr.Zero, true))
                    throw new Win32Exception();
                Task<int> stop = Task.Run(() => input.ReadByte());
                while (!child.WaitForExit(50))
                {
                    if (stop.IsCompleted)
                    {
                        stop.GetAwaiter().GetResult();
                        if (!GenerateConsoleCtrlEvent(0, 0))
                            throw new Win32Exception();
                        child.WaitForExit();
                        break;
                    }
                }
            }
            else
            {
                Task copy = CopyInput(input, child.StandardInput.BaseStream);
                child.WaitForExit();
                if (copy.IsCompleted) { copy.GetAwaiter().GetResult(); }
            }

            if (job.WaitForChildren(dotnet))
            {
                Console.Out.WriteLine("\n" + job.Name);
                Console.Error.WriteLine("\n" + job.Name);
            }
            return child.ExitCode;
        }
    }

    private static async Task CopyInput(Stream input, Stream output)
    {
        try
        {
            using (output)
                await input.CopyToAsync(output).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
    }
}
'@
    $compiler = New-Object Microsoft.CSharp.CSharpCodeProvider
    try {
        $options = New-Object System.CodeDom.Compiler.CompilerParameters
        $options.GenerateExecutable = $true
        $options.OutputAssembly = $runner
        $options.TreatWarningsAsErrors = $true
        $options.TempFiles = [System.CodeDom.Compiler.TempFileCollection]::new($tmp)
        [void]$options.ReferencedAssemblies.Add('System.dll')
        [void]$options.ReferencedAssemblies.Add('System.Management.dll')
        $jobSource = [IO.File]::ReadAllText((Join-Path $top 'web\try-windows\RunJob.cs'))
        $compiled = $compiler.CompileAssemblyFromSource($options, [string[]]@($helper, $jobSource))
        if ($compiled.Errors.HasErrors) { throw ($compiled.Errors -join [Environment]::NewLine) }
        [void]$compiled.CompiledAssembly
    } finally {
        $compiler.Dispose()
    }

    $agni = Join-Path $tools 'agni.exe'
    $web = Join-Path $tools 'agniweb.exe'
    $config = Join-Path $site 'nuget.config'
    $source = Join-Path $site 'main.agni'
    $utf8 = [Text.UTF8Encoding]::new($false)
    $feedXml = [Security.SecurityElement]::Escape($feed)
    $sources = '<configuration><packageSources><clear /><add key="here" value="{0}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>'
    [IO.File]::WriteAllText($config, ($sources -f $feedXml), $utf8)
    Copy-Item -LiteralPath (Join-Path $top 'web\example\agni.toml') -Destination $site
    $good = [IO.File]::ReadAllText((Join-Path $top 'web\example\main.agni')) -replace 'port: 51[0-9]*', 'port: 5182'
    [IO.File]::WriteAllText($source, $good, $utf8)

    if ($agniHere) {
        $dll = Join-Path $agniHere 'agni.dll'
        if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw "AGNI_HERE has no agni.dll: $agniHere" }
        Set-Env AGNI_TRY_DOTNET $dotnet
        Set-Env AGNI_TRY_DLL $dll
        Copy-Item -LiteralPath $runner -Destination $agni
    } else {
        $line = 'tool install agni --version 2.0.0 --tool-path "{0}" --configfile "{1}"' -f $tools, $config
        $answer = Invoke-Run $dotnet $line $site
        if ($answer.Code -ne 0) { throw "Could not install agni (exit code $($answer.Code)). $($answer.Text)" }
    }
    $line = 'tool install Agni.Web.Tool --version 0.3.0 --tool-path "{0}" --configfile "{1}"' -f $tools, $config
    $answer = Invoke-Run $dotnet $line $site
    if ($answer.Code -ne 0) { throw "Could not install agniweb (exit code $($answer.Code)). $($answer.Text)" }
    Set-Env PATH "$tools;$env:PATH"
    Set-Env DOTNET_ROOT ([IO.Path]::GetDirectoryName($dotnet))

    Write-Host '== build'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $answer = Invoke-Run $web 'build main.agni' $site -build
    Write-Host "first build, with downloads: $($clock.ElapsedMilliseconds) ms"
    Check ($answer.Code -eq 0) 'the website is built' "Exit code $($answer.Code). $($answer.Text)"
    if ($answer.Code -eq 0) { Write-Host $answer.Text }

    $clock.Restart()
    $answer = Invoke-Run $web 'build main.agni' $site -build
    Check ($answer.Code -eq 0) 'it is built again over the old one' "Exit code $($answer.Code). $($answer.Text)"
    Write-Host "second build: $($clock.ElapsedMilliseconds) ms"
    $clock.Restart()
    $answer = Invoke-Run $agni 'build main.agni' $site -build
    Write-Host "of this, agni build alone: $($clock.ElapsedMilliseconds) ms"
    if ($answer.Code -ne 0) { Write-Host "agni build (exit code $($answer.Code)): $($answer.Text)" }
    $files = Bin-Files
    $two = 'agniweb-front.exe main.exe'
    Check ($files -ceq $two) 'bin holds only the two programs' "bin: $files"
    $left = Temp-Left
    Check (!$left) 'nothing is left in the temporary folder' "Left in tmp: $left"
    Check (!(Test-Path -LiteralPath $stage)) 'nothing is left beside bin' "Still present: $stage"

    $hasSite = (Test-Path -LiteralPath (Join-Path $bin 'main.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $bin 'agniweb-front.exe') -PathType Leaf)
    if ($hasSite) {
        Write-Host '== moved, started from another folder, with false programs in that folder and on the PATH'
        Copy-Item -LiteralPath (Join-Path $bin 'main.exe'), (Join-Path $bin 'agniweb-front.exe') -Destination $moved
        foreach ($name in 'agniweb-front.exe', 'dotnet.exe', 'main.exe') {
            Copy-Item -LiteralPath $runner -Destination (Join-Path $evil $name)
        }

        $url = 'http://localhost:5182'
        $http = '--disable --ipv4 --noproxy "*" --silent --show-error --max-time 2'
        $port = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 5182)
        try {
            $port.ExclusiveAddressUse = $true
            $port.Start()
        } finally {
            $port.Stop()
        }
        $clock.Restart()
        $server = Start-Run $main '' $evil $evilPath -console -noRoot
        $key = Wait-Site $server
        Check ($key.Length -gt 0) 'it answers' ($server.Screen())
        Write-Host "start until the first answer: $($clock.ElapsedMilliseconds) ms"
        $server.Process.StandardInput.Close()
        $firstStop = Finish-Run $server 55

        $clock.Restart()
        $server = Start-Run $main '' $evil $evilPath -console
        $key = Wait-Site $server
        Check ($key.Length -gt 0) 'it answers after a second start' ($server.Screen())
        Write-Host "second start until the first answer: $($clock.ElapsedMilliseconds) ms"

        $note = Join-Path $runFolder 'note.json'
        [IO.File]::WriteAllText($note, '{"title":"a","count":3}', $utf8)
        $answer = if ($key) {
            $line = '{0} --config - -H "Content-Type: application/json" --data-binary "@{1}" {2}/echo' -f $http, $note, $url
            $header = $utf8.GetBytes(('header = "Authorization: Bearer {0}"' -f $key) + [char]10)
            Invoke-Run $curl $line $runFolder -seconds 5 -packet $header
        } else { @{ Code = -1; Text = 'The website did not print a key for ann.' } }
        $ok = $answer.Code -eq 0 -and $answer.Text -ceq '{"title":"a","count":3}'
        Check $ok 'a signed-in person can send data' "Expected the posted JSON (curl exit code $($answer.Code)). $($answer.Text)"
        [IO.File]::WriteAllText($note, '{}', $utf8)
        $line = '{0} -o NUL -w "%{{http_code}}" -H "Content-Type: application/json" --data-binary "@{1}" {2}/echo' -f $http, $note, $url
        $answer = if ($key) { Invoke-Run $curl $line $runFolder -seconds 5 }
        else { @{ Code = -1; Text = 'The website did not open.' } }
        $ok = $answer.Code -eq 0 -and $answer.Text.Trim() -ceq '401'
        Check $ok 'a stranger cannot' "Expected HTTP 401 (curl exit code $($answer.Code)). $($answer.Text)"

        Start-Sleep -Seconds 1
        try {
            $programs = @(Site-Processes $server.Process.Id)
            Write-Host "programs running: $($programs.Count)"
            $total = 0
            foreach ($program in $programs) {
                $memory = [long]$program.WorkingSetSize
                $total += $memory
                Write-Host "  $($program.Name): $([int][Math]::Floor($memory / 1MB)) MB"
            }
            Write-Host "  together: $([int][Math]::Floor($total / 1MB)) MB"
        } catch {
            Write-Host "Could not measure the working sets: $_"
        }
        Check (!(Test-Path -LiteralPath $mark)) 'the false programs were not run' "Decoy marker: $mark"
        $server.Process.StandardInput.Close()
        $answer = Finish-Run $server 55
        $ok = $key.Length -gt 0 -and $firstStop.Code -eq 0 -and $answer.Code -eq 0
        Check $ok 'everything ends with the program' "First stop (exit code $($firstStop.Code)): $($firstStop.Text). Second stop (exit code $($answer.Code)): $($answer.Text)"

        Write-Host '== the front file is wrong'
        [IO.File]::Delete($front)
        Refuse 'is missing' 'missing'
        [IO.File]::WriteAllText($front, 'not a program', $utf8)
        Refuse 'Not started' 'not a program'
        [IO.File]::Delete($front)
        try {
            [TryRun]::Link($front, (Join-Path $bin 'agniweb-front.exe'))
            Refuse 'only a link' 'a symbolic link'
        } catch {
            Check $false 'a symbolic link' "$_"
        } finally {
            [IO.File]::Delete($front)
            Copy-Item -LiteralPath (Join-Path $bin 'agniweb-front.exe') -Destination $front
        }
    } else {
        Write-Host 'Skipped the checks that need both programs. Fix the build and run the checks again.'
    }

    $builtFront = Join-Path $bin 'agniweb-front.exe'
    if (Test-Path -LiteralPath $builtFront -PathType Leaf) {
        if (!$hasSite) { Copy-Item -LiteralPath $builtFront -Destination $front }
        Order '{"library":"0.0.9"}' 'has version 0.3.0 and the program needs 0.0.9' 'a program of another version'
        Order '{"site":{}}' 'needs another version' 'a program that names no version'
        Order '{"library":"0.3.0"}' 'is not clear' 'the right version with a broken order'
    } else {
        Write-Host 'Skipped the checks that send orders to the front program. Fix the build so it makes that program.'
    }

    Write-Host '== broken off in the middle'
    $priors = @('none')
    if ($hasSite) { $priors += 'there' }
    foreach ($wait in 0.3, 1, 2, 3, 4, 5, 6, 7) {
        foreach ($prior in $priors) {
            if (Test-Path -LiteralPath $bin) { Remove-Item -LiteralPath $bin -Recurse -Force }
            if ($prior -eq 'there') {
                [void](New-Folder $bin)
                Copy-Item -LiteralPath $main, $front -Destination $bin
            }
            $build = Start-Run $web 'build main.agni' $site -console -build
            Start-Sleep -Milliseconds ($wait * 1000)
            $build.Process.StandardInput.Close()
            $answer = Finish-Run $build 55
            $files = Bin-Files
            $left = Temp-Left
            $stageLeft = Test-Path -LiteralPath $stage
            $whole = ($files -ceq $two) -or ($prior -eq 'none' -and $answer.Code -ne 0 -and !$files)
            $shown = if ($files) { $files } else { 'no files' }
            $delay = $wait.ToString([Globalization.CultureInfo]::InvariantCulture)
            $name = "SIGINT after $delay s, old website {0}: exit code {1}, bin: {2}" -f $prior, $answer.Code, $shown
            Check (($answer.Code -notin (-1, 125)) -and $whole -and !$left -and !$stageLeft) $name "Left in tmp: $left. Stage present: $stageLeft. $($answer.Text)"
        }
    }
    Start-Sleep -Seconds 1
    $left = Temp-Left
    Check (!$left) 'nothing is left in the temporary folder' "Left in tmp: $left"

    if (Test-Path -LiteralPath $bin) { Remove-Item -LiteralPath $bin -Recurse -Force }
    try {
        [IO.File]::AppendAllText($source, ([string][char]10 + 'fn wrong(' + [char]10), $utf8)
        $answer = Invoke-Run $web 'build main.agni' $site -build
        $binExists = Test-Path -LiteralPath $bin
        Check ($answer.Code -eq 1 -and !$binExists) "a mistake in the program: exit code $($answer.Code) and no bin" "bin present: $binExists. $($answer.Text)"
    } finally {
        [IO.File]::WriteAllText($source, $good, $utf8)
    }

    Write-Host '== something is missing'
    Lacks $basePath 'agni was not found' 'no agni'
    Copy-Item -LiteralPath $runner -Destination (Join-Path $old 'agni.exe')
    Lacks "$old;$basePath" 'has 1.9.0' 'an old agni'
} catch {
    $detail = "$_" + [Environment]::NewLine + $_.ScriptStackTrace
    Check $false 'could not finish the checks. Fix the problem below and run the script again.' $detail
} finally {
    foreach ($run in @($running.Values)) {
        try {
            End-Run $run
        } catch {
            Check $false 'could not clean up a process' "$_"
        } finally {
            $run.Job.Dispose()
            $run.Process.Dispose()
        }
    }
    foreach ($job in $buildJobs) {
        try {
            $job.Stop()
        } catch {
            Check $false 'could not end a build server' "$_"
        } finally {
            $job.Dispose()
        }
    }
    foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
}

Write-Host "$passed passed, $failed failed"
if ($failed) {
    Write-Host 'Review the failed checks above, fix the reported problems, and run the script again.'
    exit 1
}
exit 0
