$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    & dotnet run --project tools/Release/Release.csproj -- @args
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
