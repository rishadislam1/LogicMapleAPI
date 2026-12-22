# Project one documented RAD-on course page in memory. No network, file writes or publication.
param([Parameter(Mandatory)]$Page)
$ErrorActionPreference='Stop'
function Read-PolonUuid([string]$Value) {
    $parsed = [guid]::Empty
    if (![guid]::TryParseExact($Value, 'D', [ref]$parsed) -or $parsed -eq [guid]::Empty) {
        throw 'Missing or malformed POL-on UUID'
    }
    $parsed.ToString('D')
}
if ($Page.results -isnot [array] -or $Page.results.Count -gt 100) { throw 'Invalid course page' }
$seen = @{}
foreach ($course in $Page.results) {
    foreach ($instance in $course.courseInstances) {
        $mode = switch ("$($instance.formCode)|$($instance.formName)") {
            '1|stacjonarne' { 'full-time' }
            '2|niestacjonarne' { 'part-time' }
            default { throw 'Review study mode dictionary' }
        }
        $record = [ordered]@{
            'main-institution-uuid' = Read-PolonUuid $course.mainInstitutionUuid
            'leading-institution-uuid' = Read-PolonUuid $course.leadingInstitutionUuid
            'course-uuid' = Read-PolonUuid $course.courseUuid
            'external-id' = Read-PolonUuid $instance.courseInstanceUuid
            'form-code' = [string]$instance.formCode
            'study-mode' = $mode
        }
        if ($record['course-uuid'] -eq $record['external-id']) { throw 'Invalid course instance' }
        $key = $record['external-id']
        $scope = $record.Values -join '|'
        if ($seen.ContainsKey($key)) {
            if ($seen[$key] -ne $scope) { throw 'Conflicting instance scope' }
            continue
        }
        $seen[$key] = $scope
        [pscustomobject]$record
    }
}
