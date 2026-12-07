param(
    [string]$PrinterUri = 'ipp://192.168.50.2/ipp/print'
)

$ErrorActionPreference = 'Stop'

function Write-IppUInt16([System.IO.Stream]$Stream, [int]$Value) {
    $Stream.WriteByte([byte](($Value -shr 8) -band 255))
    $Stream.WriteByte([byte]($Value -band 255))
}

function Write-IppAttribute([System.IO.Stream]$Stream, [byte]$Tag, [string]$Name, [string]$Value) {
    $nameBytes = [System.Text.Encoding]::UTF8.GetBytes($Name)
    $valueBytes = [System.Text.Encoding]::UTF8.GetBytes($Value)
    $Stream.WriteByte($Tag)
    Write-IppUInt16 $Stream $nameBytes.Length
    $Stream.Write($nameBytes, 0, $nameBytes.Length)
    Write-IppUInt16 $Stream $valueBytes.Length
    $Stream.Write($valueBytes, 0, $valueBytes.Length)
}

function Read-IppUInt16([byte[]]$Data, [ref]$Cursor) {
    $value = (([int]$Data[$Cursor.Value]) -shl 8) -bor [int]$Data[$Cursor.Value + 1]
    $Cursor.Value += 2
    return $value
}

function Convert-IppValue([byte]$Tag, [byte[]]$Value) {
    if (($Tag -eq 0x21 -or $Tag -eq 0x23) -and $Value.Length -eq 4) {
        return [string]((([long]$Value[0]) -shl 24) -bor (([long]$Value[1]) -shl 16) -bor (([long]$Value[2]) -shl 8) -bor [long]$Value[3])
    }
    if ($Tag -eq 0x22 -and $Value.Length -eq 1) {
        return [string]($Value[0] -ne 0)
    }
    return [System.Text.Encoding]::UTF8.GetString($Value).Trim([char]0, ' ', "`r", "`n")
}

$stream = [System.IO.MemoryStream]::new()
$stream.WriteByte(2) # IPP version major (one byte)
$stream.WriteByte(0) # IPP version minor (one byte)
Write-IppUInt16 $stream 0x000B # Get-Printer-Attributes
Write-IppUInt16 $stream 0
Write-IppUInt16 $stream 1 # request ID
$stream.WriteByte(0x01) # operation-attributes-tag
Write-IppAttribute $stream 0x47 'attributes-charset' 'utf-8'
Write-IppAttribute $stream 0x48 'attributes-natural-language' 'en'
Write-IppAttribute $stream 0x45 'printer-uri' $PrinterUri

$requestedAttributes = @(
    'printer-name',
    'printer-uri-supported',
    'ipp-versions-supported',
    'operations-supported',
    'document-format-supported',
    'media-supported',
    'sides-supported',
    'print-color-mode-supported',
    'print-scaling-supported',
    'print-scaling-default'
)
for ($i = 0; $i -lt $requestedAttributes.Count; $i++) {
    $name = if ($i -eq 0) { 'requested-attributes' } else { '' }
    Write-IppAttribute $stream 0x44 $name $requestedAttributes[$i]
}
$stream.WriteByte(0x03) # end-of-attributes-tag
$requestBytes = $stream.ToArray()
$stream.Dispose()

$endpoint = [System.UriBuilder]::new('http', ([uri]$PrinterUri).Host, 631, ([uri]$PrinterUri).AbsolutePath).Uri
$response = $null
$requestStream = $null
$responseStream = $null
try {
    $request = [System.Net.HttpWebRequest]::Create($endpoint)
    $request.Method = 'POST'
    $request.ContentType = 'application/ipp'
    $request.ContentLength = $requestBytes.Length
    $request.Proxy = $null
    $requestStream = $request.GetRequestStream()
    $requestStream.Write($requestBytes, 0, $requestBytes.Length)
    $requestStream.Dispose()
    $requestStream = $null

    try {
        $response = $request.GetResponse()
    } catch [System.Net.WebException] {
        $response = $_.Exception.Response
        if ($null -eq $response) { throw }
    }
    $httpStatus = [int]$response.StatusCode
    $httpReason = $response.StatusDescription
    $responseStream = $response.GetResponseStream()
    $responseBuffer = [System.IO.MemoryStream]::new()
    $responseStream.CopyTo($responseBuffer)
    $body = $responseBuffer.ToArray()
    $responseBuffer.Dispose()
    Write-Output ("HTTP response: {0} {1}" -f $httpStatus, $httpReason)
    if ($httpStatus -lt 200 -or $httpStatus -ge 300) {
        if ($body.Length -gt 0) { Write-Output ([System.Text.Encoding]::UTF8.GetString($body)) }
        return
    }
    if ($body.Length -lt 8) {
        Write-Output ("IPP response was too short ({0} bytes). Content-Type: {1}" -f $body.Length, $response.Content.Headers.ContentType)
        if ($body.Length -gt 0) { Write-Output ([System.Text.Encoding]::UTF8.GetString($body)) }
        return
    }

    $ippStatus = (([int]$body[2]) -shl 8) -bor [int]$body[3]
    $statusName = switch ($ippStatus) {
        0x0000 { 'successful-ok' }
        0x0001 { 'successful-ok-ignored-or-substituted-attributes' }
        0x0400 { 'client-error-bad-request (malformed IPP syntax)' }
        0x0404 { 'client-error-not-found' }
        0x040B { 'client-error-attributes-or-values-not-supported' }
        0x0503 { 'server-error-version-not-supported' }
        default { 'other IPP status' }
    }
    Write-Output ("IPP status: 0x{0:X4} ({1})" -f $ippStatus, $statusName)

    $cursor = 8
    $group = 0
    $previousName = ''
    $attributes = [System.Collections.Generic.List[string]]::new()
    while ($cursor -lt $body.Length) {
        $tag = $body[$cursor]
        $cursor++
        if ($tag -eq 0x03) { break }
        if ($tag -le 0x0F) { $group = $tag; $previousName = ''; continue }
        if ($cursor + 2 -gt $body.Length) { break }
        $nameLength = Read-IppUInt16 $body ([ref]$cursor)
        if ($cursor + $nameLength + 2 -gt $body.Length) { break }
        $name = [System.Text.Encoding]::UTF8.GetString($body, $cursor, $nameLength)
        $cursor += $nameLength
        $valueLength = Read-IppUInt16 $body ([ref]$cursor)
        if ($cursor + $valueLength -gt $body.Length) { break }
        $value = New-Object byte[] $valueLength
        [array]::Copy($body, $cursor, $value, 0, $valueLength)
        $cursor += $valueLength
        if ($name.Length -gt 0) { $previousName = $name }
        if ($previousName.Length -gt 0) {
            $attributes.Add(("{0}: {1}" -f $previousName, (Convert-IppValue $tag $value)))
        }
    }

    if ($attributes.Count -gt 0) {
        Write-Output 'Printer response attributes:'
        $attributes | Select-Object -Unique | ForEach-Object { Write-Output ("  " + $_) }
    }
} finally {
    if ($null -ne $requestStream) { $requestStream.Dispose() }
    if ($null -ne $responseStream) { $responseStream.Dispose() }
    if ($null -ne $response) { $response.Dispose() }
}
