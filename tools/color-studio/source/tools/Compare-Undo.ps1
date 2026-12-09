param(
    [string]$Before = (Join-Path $PSScriptRoot '..\captures\before.json'),
    [string]$Undo = (Join-Path $PSScriptRoot '..\captures\undo.json')
)
$ErrorActionPreference = 'Stop'
$beforeState = Get-Content -Raw -LiteralPath $Before | ConvertFrom-Json
$undoState = Get-Content -Raw -LiteralPath $Undo | ConvertFrom-Json
if ($beforeState.DrawingKey -ne $undoState.DrawingKey -or $beforeState.Model -ne $undoState.Model) {
    throw 'These captures do not belong to the same drawing/model.'
}
$beforeParts = @{}
$undoParts = @{}
foreach ($part in $beforeState.Parts) {
    $key = [string]$part.ObjectId
    if ($beforeParts.ContainsKey($key)) { throw "Duplicate drawing object in before capture: $key" }
    $beforeParts[$key] = $part
}
foreach ($part in $undoState.Parts) {
    $key = [string]$part.ObjectId
    if ($undoParts.ContainsKey($key)) { throw "Duplicate drawing object in undo capture: $key" }
    $undoParts[$key] = $part
}
$differences = [System.Collections.Generic.List[string]]::new()
foreach ($key in $beforeParts.Keys) {
    if (-not $undoParts.ContainsKey($key)) { $differences.Add("Missing object after undo: $key"); continue }
    $beforeJson = $beforeParts[$key] | ConvertTo-Json -Depth 15 -Compress
    $undoJson = $undoParts[$key] | ConvertTo-Json -Depth 15 -Compress
    if ($beforeJson -cne $undoJson) { $differences.Add("Color/hatch state differs: $key") }
}
foreach ($key in $undoParts.Keys) {
    if (-not $beforeParts.ContainsKey($key)) { $differences.Add("New object after undo: $key") }
}
if ($differences.Count -gt 0) {
    $differences | Write-Output
    throw "Undo color-state comparison FAILED: $($differences.Count) difference(s)."
}
Write-Output "PASS: color/hatch states match for all $($beforeParts.Count) parts. This does not verify geometry, legend or visual output."
