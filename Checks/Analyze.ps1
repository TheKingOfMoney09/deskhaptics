$ErrorActionPreference = 'Stop'
$folder = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$null = New-Item -ItemType Directory -Path $folder
$analyzer = Join-Path $PSScriptRoot '../Analyze/bin/Debug/net10.0/Analyze.dll'
$csv = Join-Path $folder 'synthetic.csv'
$log = Join-Path $folder 'synthetic.json'
Set-Content $log '{"Schema":1,"TickRate":1000,"Entries":[{"Id":"b","Status":"Completed","StartTicks":0,"EndTicks":10000,"Trial":{"Baseline":true,"Hz":65,"Db":-36}},{"Id":"t","Status":"Completed","WindowsVolume":60,"AppVolume":100,"StartTicks":10000,"EndTicks":18000,"Trial":{"Baseline":false,"Hz":85,"Db":-18}},{"Id":"p","Status":"Completed","StartTicks":18000,"EndTicks":21000,"Trial":{"Preview":true,"Baseline":false,"Hz":65,"Db":-6}}]}'
foreach ($rate in 100, 170, 250) {
    $rows = [Collections.Generic.List[string]]::new()
    $rows.Add('Time (s);Acceleration x (m/s²);Acceleration y (m/s²);Acceleration z (m/s²)')
    for ($i = 0; $i -le 20 * $rate; $i++) {
        $time = $i / $rate
        $motion = 0
        if ($time -ge 11 -and $time -lt 15) {
            $motion = 0.2 * [Math]::Sin(2 * [Math]::PI * 85 * $time)
        }
        $rows.Add("$time;0;0;$(9.81 + $motion)".Replace('.', ','))
    }
    Set-Content $csv $rows -Encoding utf8
    $data = dotnet $analyzer $csv $log 2 | ConvertFrom-Csv
    if ($LASTEXITCODE -ne 0 -or $data.Count -ne 2) { throw 'Import failed' }
    if ([double]$data[0].rms_combined -gt 0.00001) { throw 'Gravity removal failed' }
    if ($data[1].windows_pct -ne '60' -or $data[1].app_pct -ne '100') { throw 'Volume missing' }
    if ($rate -le 170 -and $data[1].tone_z) { throw 'Aliased frequency reported' }
    if ($rate -eq 250) {
        $expected = 0.2 / [Math]::Sqrt(2)
        foreach ($value in $data[1].rms_combined, $data[1].tone_z, $data[1].above_baseline_rms) {
            if ([Math]::Abs([double]$value - $expected) -gt 0.00001) { throw 'Incorrect RMS' }
        }
    }
}
Add-Content $csv $rows[-1]
dotnet $analyzer $csv $log 2
if ($LASTEXITCODE -eq 0) { throw 'Duplicate timestamp accepted' }
Write-Host 'Analysis checks passed.'
