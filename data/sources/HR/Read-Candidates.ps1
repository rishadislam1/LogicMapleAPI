# PowerShell 7. Read only the reviewed public release. Emit candidates to stdout.
$ErrorActionPreference = 'Stop'
$url='https://data.gov.hr/ckan/dataset/66cc26c0-5d04-446b-9c46-7127041ec63a/resource/6acef42a-0ea6-441c-a9a0-a9d84e14a9b1/download/data.csv'
$resp=Invoke-WebRequest $url -MaximumRedirection 0 -TimeoutSec 20
$bytes=$resp.RawContentStream.ToArray()
if($bytes.Length -ne 542144){throw "unexpected size"}
$sha=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
if ($sha -ne '7dd01dede66ea0cc145357fac58e4b48de35dbf595b298df688314dd265bc1a1') {
    throw 'Release changed. Review source rights, schema and contents before revising this pin.'
}
$rows = [Text.UTF8Encoding]::new($false,$true).GetString($bytes) | ConvertFrom-Csv
$names = @{}
foreach ($row in $rows) {
    foreach ($role in 'Nositelj','Izvodjac') {
        $name = ($row.$role.Trim() -replace '\s+', ' ').Normalize()
        if (!$name -or $name -match '^[=+@-]') { throw 'Missing or unsafe institution label' }
        if (!$names.ContainsKey($name)) {
            $id = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($name)))
            $names[$name] = [ordered]@{
                'external-id' = 'hr-' + $id.Substring(0,20).ToLowerInvariant()
                name = $name
                holder = 0
                provider = 0
                'candidate-hosts' = ''
                status = 'pending'
                'first-record' = $row.Sifra
                source = 'hr-register'
            }
        }
        if ($role -eq 'Nositelj') { $names[$name].holder++ } else { $names[$name].provider++ }
    }
}
$names.Values | ForEach-Object { [pscustomobject]$_ } | Sort-Object 'external-id' | ConvertTo-Csv
