param(
    [string]$Game = "${env:ProgramFiles(x86)}/Steam/steamapps/common/My Summer Car"
)

$ErrorActionPreference = 'Stop'
$managed = (Resolve-Path -LiteralPath (Join-Path $Game 'mysummercar_Data/Managed')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$output = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'dist')

& $compiler /nologo /noconfig /nostdlib /target:library /optimize+ /warnaserror+ `
    "/reference:$managed/mscorlib.dll" "/reference:$managed/System.dll" `
    "/reference:$managed/System.Core.dll" `
    "/reference:$managed/UnityEngine.dll" "/reference:$managed/MSCLoader.dll" "/reference:$managed/PlayMaker.dll" `
    "/reference:$managed/Assembly-CSharp.dll" "/reference:$managed/ES2.dll" `
    "/out:$($output.FullName)/JaniRace.dll" (Join-Path $PSScriptRoot 'JaniRace.cs') (Join-Path $PSScriptRoot 'FirstRace.cs')
if ($LASTEXITCODE -ne 0) {
    throw "JaniRace compilation failed with exit code $LASTEXITCODE."
}
