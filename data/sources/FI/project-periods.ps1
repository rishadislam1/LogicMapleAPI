# Project parent periods only. Verify option-specific overrides before staging.
param([Parameter(Mandatory)]$Offering)
$ErrorActionPreference = 'Stop'
if ($Offering.oid -notmatch '^1\.2\.246\.562\.17\.[0-9]+$') { throw 'Invalid implementation OID' }
$seen = @{}
foreach ($call in $Offering.haut) {
    if ($call.oid -notmatch '^1\.2\.246\.562\.29\.[0-9]+$') { throw 'Invalid application OID' }
    $route = switch ($call.hakutapa.koodiUri) {
        'hakutapa_01' { 'joint' }
        'hakutapa_02' { 'separate' }
        default { 'review' }
    }
    foreach ($period in $call.hakuajat) {
        $key = "$($call.oid)|$route|$($period.alkaa)|$($period.paattyy)"
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        [pscustomobject]@{
            'external-id' = $Offering.oid
            'application-id' = $call.oid
            'application-type' = $route
            opens = $period.alkaa
            cutoff = $period.paattyy
            'date-status' = if ($period.paattyy) { 'review' } else { 'unknown' }
        }
    }
}
