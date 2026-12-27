<#
.SYNOPSIS
  Creates a folder with a generated repository (and its own local origin) to try NextDiffer without real code.
#>
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
if (Test-Path $Folder) { throw "$Folder already exists. Choose a new folder." }

$origin = Join-Path $Folder 'origins\Webshop.git'
$work = Join-Path $Folder 'repos\Webshop'
New-Item -ItemType Directory -Force $origin, $work | Out-Null

function Invoke-Git {
    git -C $work -c user.name='Sample Author' -c user.email='sample@example.invalid' -c commit.gpgsign=false -c core.autocrlf=false -c core.hooksPath= @args
    if ($LASTEXITCODE -ne 0) { throw "git $args failed" }
}
function Set-Sample([string]$Path, [string[]]$Lines) {
    $full = Join-Path $work $Path
    New-Item -ItemType Directory -Force (Split-Path $full) | Out-Null
    [IO.File]::WriteAllText($full, ($Lines -join "`n") + "`n")
}
function Save-Commit([string]$Message) { Invoke-Git add -A; Invoke-Git commit -q -m $Message }
function Get-ClassLines([string]$Name, [int]$Count) {
    'namespace Webshop;', '', "public class $Name", '{'
    1..$Count | ForEach-Object { "    public int Step$_(int value) => value + $_;" }
    '}'
}

git init -q --bare -b master $origin
Invoke-Git init -q -b master
Invoke-Git remote add origin $origin
Set-Sample 'src/Orders/OrderService.cs' (Get-ClassLines OrderService 120)
Set-Sample 'src/Orders/OldPrice.cs' (Get-ClassLines Price 30)
Set-Sample 'src/Legacy/Exporter.cs' (Get-ClassLines Exporter 25)
Set-Sample 'src/Webshop.csproj' '<Project Sdk="Microsoft.NET.Sdk">', '  <PropertyGroup>', '    <TargetFramework>net10.0</TargetFramework>', '  </PropertyGroup>', '</Project>'
Set-Sample 'config/settings.json' '{', '"timeout": 30,', '"retries": 3', '}'
1..40 | ForEach-Object { Set-Sample "src/Generated/Part$_.cs" (Get-ClassLines "Part$_" 80) }
Save-Commit 'Initial webshop'
Invoke-Git push -q -u origin master
Invoke-Git remote set-head origin -a | Out-Null

Invoke-Git switch -q -c feature/faster-orders
$service = Get-ClassLines OrderService 120
$service[13] = '    public int Step10(int value) => checked(value * 10);'
$service[93] = '    public int Step90(int value) => Math.Max(value, 90);'
Set-Sample 'src/Orders/OrderService.cs' $service
Set-Sample 'src/Orders/OrderCache.cs' (Get-ClassLines OrderCache 12)
Save-Commit 'Add an order cache'
Invoke-Git mv src/Orders/OldPrice.cs src/Orders/Price.cs
Invoke-Git rm -q src/Legacy/Exporter.cs
Set-Sample 'src/Webshop.csproj' '<Project Sdk="Microsoft.NET.Sdk">', '  <PropertyGroup>', '    <TargetFramework>net11.0</TargetFramework>', '  </PropertyGroup>', '</Project>'
Set-Sample 'config/settings.json' '{', '  "timeout": 30,', '  "retries": 3', '}'
[IO.File]::WriteAllBytes((Join-Path $work 'logo.bin'), [byte[]](0..255))
Save-Commit 'Remove the exporter and move to .NET 11'
1..40 | ForEach-Object {
    $lines = Get-ClassLines "Part$_" 80
    $lines[20] = "    public int Step17(int value) => value - $_;"
    Set-Sample "src/Generated/Part$_.cs" $lines
}
Save-Commit 'Regenerate parts'

# Newer work on master that must not show up as a change of the branch
Invoke-Git switch -q master
Set-Sample 'src/OnlyOnMaster.cs' (Get-ClassLines OnlyOnMaster 5)
Save-Commit 'Later work on master'
Invoke-Git push -q
Invoke-Git switch -q feature/faster-orders

Set-Sample 'notes/todo.md' '# To do', '- Not committed yet'
Write-Host "Created $work"
