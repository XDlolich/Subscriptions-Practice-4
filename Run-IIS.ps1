param([int]$Port=5188)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$site = Join-Path $PSScriptRoot '.iis'
$dotnet = (Get-Command dotnet.exe).Source
& $dotnet publish Subscriptions/Subscriptions.csproj --no-restore -c Release -o $site -p:AspNetCoreHostingModel=OutOfProcess
if ($LASTEXITCODE) {throw 'Publish failed'}
$config = Join-Path $site web.config
[xml]$xml=Get-Content $config -Raw
$xml.configuration.location.'system.webServer'.aspNetCore.processPath=$dotnet
$xml.Save($config)
$bytes=New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:Jwt__Key=[Convert]::ToBase64String($bytes)
$env:ConnectionStrings__DefaultConnection="Data Source=$site/smoke.db;Foreign Keys=True"
$iis="$env:ProgramFiles/IIS Express"
$hostFile=Join-Path $PSScriptRoot 'applicationhost.config'
[xml]$settings=Get-Content "$iis/config/templates/PersonalWebServer/applicationhost.config" -Raw
$c=$settings.configuration
$s=$c.'system.applicationHost'.sites.site
$s.application.virtualDirectory.physicalPath=$site
$s.bindings.binding.bindingInformation=":${Port}:localhost"
function Add-IisElement($parent,$tag,$attrs){
    $node=$settings.CreateElement($tag)
    foreach($key in $attrs.Keys){$node.SetAttribute($key,$attrs[$key])}
    [void]$parent.AppendChild($node)
}
$group=$settings.SelectSingleNode("//sectionGroup[@name='system.webServer']")
if (!$group.SelectSingleNode("section[@name='aspNetCore']")){
    Add-IisElement $group section @{name='aspNetCore';overrideModeDefault='Allow'}
}
$globalModules=$c.'system.webServer'.globalModules
if (!$globalModules.SelectSingleNode("add[@name='AspNetCoreModuleV2']")){
    Add-IisElement $globalModules add @{name='AspNetCoreModuleV2';image="$iis/Asp.Net Core Module/V2/aspnetcorev2.dll"}
}
$modules=$settings.SelectSingleNode('//modules')
if (!$modules.SelectSingleNode("add[@name='AspNetCoreModuleV2']")){
    Add-IisElement $modules add @{name='AspNetCoreModuleV2'}
}
$settings.Save($hostFile)
& "$iis/iisexpress.exe" "/config:$hostFile" "/site:WebSite1" /systray:false
