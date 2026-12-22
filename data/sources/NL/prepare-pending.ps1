# Offline conversion only. Input is a licensed DUO CSV. Never overwrite an existing review file.
param([Parameter(Mandatory)][string]$InputCsv, [Parameter(Mandatory)][string]$OutputCsv)
$ErrorActionPreference='Stop'
$r=Import-Csv -LiteralPath $InputCsv -Encoding utf8
$groups=$r | Where-Object ONDERWIJSAANBIEDERID | Group-Object ONDERWIJSAANBIEDERID | Sort-Object Name
$seed=foreach($g in $groups){
    $names=@($g.Group.ONDERWIJSAANBIEDER_NAAM|Sort-Object -Unique)
    if($names.Count -ne 1 -or $names[0] -match '^[=+@-]|[\r\n]' -or $g.Name -cnotmatch '^[0-9]{3}A[0-9]{3}$'){throw 'Identity review required'}
    if ([string]::IsNullOrWhiteSpace($names[0]) -or $names[0] -match '^\s+[=+@-]' -or
        ($g.Group.ONDERWIJSBESTUURID -cnotmatch '^[0-9]{3}B[0-9]{3}$') -or
        ($g.Group.ONDERWIJSLOCATIECODE -cnotmatch '^([0-9]{3}X[0-9]{3})?$')) {
        throw 'Invalid RIO provider references'
    }
    $hosts=foreach($link in $g.Group.WEBSITE){
        $uri=$null
        if([uri]::TryCreate($link,[UriKind]::Absolute,[ref]$uri) -and $uri.Scheme -eq 'https' -and !$uri.UserInfo -and $uri.IdnHost -match '^[a-z0-9][a-z0-9.-]+\.[a-z]{2,}$'){$uri.IdnHost}
    }
    [pscustomobject]@{
        'external-id'=$g.Name
        name=$names[0]
        'board-ids'=(($g.Group.ONDERWIJSBESTUURID|Sort-Object -Unique) -join '|')
        'location-ids'=(($g.Group.ONDERWIJSLOCATIECODE|Where-Object {$_}|Sort-Object -Unique) -join '|')
        'candidate-hosts'=(($hosts|Sort-Object -Unique) -join '|')
        status='pending'
    }
}
if (!$seed) {throw 'No RIO providers'}
$seed | Export-Csv -LiteralPath $OutputCsv -NoClobber -Encoding utf8NoBOM
$seed.Count
($seed | Where-Object 'candidate-hosts').Count
($r | Where-Object { $_.AANGEBODEN_OPLEIDINGCODE -and !$_.ONDERWIJSLOCATIECODE }).Count
Get-FileHash -LiteralPath $OutputCsv|Select-Object -ExpandProperty Hash
