. "$PSScriptRoot/env.ps1"
foreach ($project in 'Host','Studio','Cli','Check','Saver','Cef') {
    Invoke-Dotnet restore "$root/src/$project/$project.csproj" '-p:SelfContained=true' '-p:Platform=x64'
}
Invoke-Dotnet restore "$root/installer/Stillwall.wixproj"

