<#
.SYNOPSIS
    Henter alt indhold fra dine itslearning-rum og gemmer det lokalt.

.DESCRIPTION
    Gør det samme som browseren: logger ind via login-formularen (cookie-session),
    henter dine rum, gennemgår hvert rums ressource-mapper (Resources/ContentMap)
    rekursivt og åbner hvert element for at finde og hente filen bag det.
    Elementer der ikke er filer (sider, links, opgaver ...) gemmes som .url + .html.

    Mappestruktur:   <OutputDir>\<Rum>\<Mappe>\<Undermappe>\fil.pdf
    Metadata:        <OutputDir>\courses.json, <OutputDir>\<Rum>\_resources.json
    Rå API-svar:     <OutputDir>\_raw\   (med -SaveRaw, nyttigt til fejlfinding)
    Logs:            <OutputDir>\_logs\itscopy_<tid>.log  (alt output fra kørslen)
                     <OutputDir>\_logs\hentet.csv          (alt hentet, på tværs af kørsler)

    Scriptet kan køres igen; allerede hentede elementer springes over (se -Force).

.PARAMETER Site
    fx "dinskole" eller "https://dinskole.itslearning.com".

.PARAMETER Username
    itslearning-brugernavn (native login). Kodeordet spørges der om.
    Uden -Username bruges det login, der er gemt med -Setup.

.PARAMETER Setup
    Gem login krypteret (Windows DPAPI, kun din bruger på denne maskine kan læse det)
    og opret en planlagt opgave, der henter nyt hver -EveryHours time (standard 6).
    -Course/-CourseId/-FolderId/-OutputDir tages med i den planlagte kørsel.

.PARAMETER RemoveSetup
    Fjern den planlagte opgave og det gemte login.

.PARAMETER Cookie
    Alternativ til login: Cookie-headeren fra en indlogget browser
    (F12 > Network > en request til itslearning > Request Headers > cookie).

.PARAMETER CourseId
    Hent kun disse rum (id'er), i stedet for alle rum fra forsiden.

.PARAMETER FolderId
    Hent kun disse mapper (fx 123456 fra .../Resources/ContentMap?FolderID=123456).

.PARAMETER Course
    Hent kun rum hvis navn matcher et af disse wildcard-mønstre, fx "*Matematik*".

.PARAMETER ListOnly
    Vis kun hvad der findes, download intet.

.PARAMETER SaveRaw
    Gem alle rå JSON-svar i _raw\ (brug det hvis noget ikke virker).

.EXAMPLE
    .\itscopy.ps1 -Site dinskole -Username ditbrugernavn -ListOnly -SaveRaw

.EXAMPLE
    .\itscopy.ps1 -Site dinskole -Username ditbrugernavn -Setup -OutputDir D:\Skole
    Gemmer login og henter automatisk hver 6. time. Derefter virker også: .\itscopy.ps1 -Site dinskole

.EXAMPLE
    .\itscopy.ps1 -Site dinskole -Username ditbrugernavn -Course '*Programmering*' -OutputDir D:\Skole

.EXAMPLE
    .\itscopy.ps1 -Site dinskole -Cookie 'ASP.NET_SessionId=...; CUI=...' -FolderId 123456
#>
[CmdletBinding(DefaultParameterSetName = 'Password')]
param(
    [Parameter(ParameterSetName = 'Password', Mandatory)]
    [Parameter(ParameterSetName = 'Cookie', Mandatory)]
    [Parameter(ParameterSetName = 'Setup', Mandatory)]
    [string]$Site,

    [string]$OutputDir = (Join-Path (Get-Location) 'itslearning-backup'),

    [Parameter(ParameterSetName = 'Password')]
    [Parameter(ParameterSetName = 'Setup')]
    [string]$Username,

    [Parameter(ParameterSetName = 'Password')]
    [securestring]$Password,

    [Parameter(ParameterSetName = 'Cookie', Mandatory)]
    [string]$Cookie,

    [Parameter(ParameterSetName = 'Setup', Mandatory)]
    [switch]$Setup,

    [Parameter(ParameterSetName = 'Setup')]
    [ValidateRange(1, 168)]
    [int]$EveryHours = 6,

    [Parameter(ParameterSetName = 'RemoveSetup', Mandatory)]
    [switch]$RemoveSetup,

    [string[]]$CourseId,

    [string[]]$FolderId,

    [string[]]$Course,

    [switch]$ListOnly,

    [switch]$SaveRaw,

    [switch]$Force,

    [int]$DelayMs = 200
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # gør Invoke-WebRequest markant hurtigere i PS 5.1
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$CredPath = Join-Path $env:APPDATA 'itscopy\cred.xml'
$TaskName = 'itscopy'

if ($RemoveSetup) {
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "Planlagt opgave '$TaskName' fjernet."
    }
    if (Test-Path -LiteralPath $CredPath) {
        Remove-Item -LiteralPath $CredPath -Force
        Write-Host "Gemt login slettet ($CredPath)."
    }
    return
}

if ($Site -match '^https?://') { $BaseUrl = $Site.TrimEnd('/') }
elseif ($Site -like '*.*')     { $BaseUrl = "https://$Site" }
else                           { $BaseUrl = "https://$Site.itslearning.com" }
$SiteHost = ([uri]$BaseUrl).Host

$OutputDir    = [IO.Path]::GetFullPath($OutputDir)
$ManifestPath = Join-Path $OutputDir '.itscopy-manifest.json'
$RawDir       = Join-Path $OutputDir '_raw'
$LogDir       = Join-Path $OutputDir '_logs'
$HistoryPath  = Join-Path $LogDir 'hentet.csv'
# Excel kræver BOM for at vise æøå; "UTF8" er med BOM i PS 5.1 men uden i PS 7
$CsvEncoding  = if ($PSVersionTable.PSVersion.Major -ge 6) { 'utf8BOM' } else { 'UTF8' }
$UserAgent    = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/156.0.0.0 Safari/537.36'

$script:Web       = $null
$script:User      = $null
$script:Plain     = $null
$script:Manifest  = @{}
$script:Visited   = New-Object 'System.Collections.Generic.HashSet[string]'
$script:UsedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$script:Failed    = New-Object System.Collections.Generic.List[object]
$script:Stats     = @{ Files = 0; Pages = 0; Skipped = 0 }

#region Hjælpefunktioner

function Get-StatusCode($ErrorRecord) {
    $resp = $ErrorRecord.Exception.Response
    if ($resp) { return [int]$resp.StatusCode }
    return 0
}

function Get-Header($Response, [string]$Name) {
    try {
        if (-not $Response.Headers.ContainsKey($Name)) { return $null }
        $v = $Response.Headers[$Name]
        if ($v -is [string]) { return $v }
        return (@($v) -join ', ')
    } catch { return $null }
}

function Get-ResponseUri($Response) {
    $b = $Response.BaseResponse
    if ($b.ResponseUri)    { return $b.ResponseUri }                # PS 5.1
    if ($b.RequestMessage) { return $b.RequestMessage.RequestUri }  # PS 7+
    return $null
}

function Test-ItslHost([string]$Url) {
    try { return ([uri]$Url).Host -match '(^|\.)itslearning\.' } catch { return $false }
}

function Get-AbsoluteUrl([string]$Url, $Base = $BaseUrl) {
    if (-not $Url) { return $null }
    try { return ([uri]::new([uri]"$Base", [System.Net.WebUtility]::HtmlDecode($Url).Trim())).AbsoluteUri } catch { return $null }
}

# Første ikke-tomme værdi blandt flere mulige property-navne
function Get-Prop($Object, [string[]]$Names) {
    if ($null -eq $Object -or $Object -isnot [psobject]) { return $null }
    foreach ($n in $Names) {
        $p = $Object.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -ne '') { return $p.Value }
    }
    return $null
}

function Get-SafeName([string]$Name, [int]$Max = 80) {
    if ([string]::IsNullOrWhiteSpace($Name)) { $Name = 'unavngivet' }
    $n = $Name
    foreach ($c in [IO.Path]::GetInvalidFileNameChars()) { $n = $n.Replace($c, '_') }
    $n = $n.Trim().TrimEnd('.')
    if ($n.Length -gt $Max) { $n = $n.Substring(0, $Max).Trim() }
    if (-not $n) { $n = 'unavngivet' }
    if ($n -match '^(CON|PRN|AUX|NUL|COM\d|LPT\d)$') { $n = "_$n" }
    return $n
}

# Samme titel to gange i samme mappe får element-id'et på
function Get-TargetPath([string]$Dir, [string]$Base, [string]$Ext, $Id) {
    $path = Join-Path $Dir ($Base + $Ext)
    if (-not $script:UsedPaths.Add($path)) {
        $path = Join-Path $Dir ("$Base ($Id)" + $Ext)
        [void]$script:UsedPaths.Add($path)
    }
    return $path
}

function Get-RelativePath([string]$Path) {
    return $Path.Substring($OutputDir.Length).TrimStart('\')
}

function New-Dir([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { [void](New-Item -ItemType Directory -Path $Path -Force) }
}

function Save-Json($Object, [string]$Path) {
    $Object | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Path -Encoding UTF8
}

# Én linje pr. hentet element i _logs\hentet.csv (samles på tværs af kørsler)
function Add-History([string]$Kind, $Entry, [string]$Path) {
    New-Dir $LogDir
    [pscustomobject]@{
        Tid   = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        Type  = $Kind
        Mappe = $Entry.Folder
        Titel = $Entry.Title
        Fil   = $Entry.SavedAs
        Bytes = (Get-Item -LiteralPath $Path).Length
        Url   = $Entry.Url
    } | Export-Csv -LiteralPath $HistoryPath -Append -NoTypeInformation -Encoding $CsvEncoding -Delimiter ';'
}

#endregion

#region Login

function Get-HiddenFields([string]$Html) {
    $fields = [ordered]@{}
    foreach ($m in [regex]::Matches($Html, '(?is)<input\b[^>]*>')) {
        $tag = $m.Value
        if ($tag -notmatch '(?i)type\s*=\s*["'']?hidden') { continue }
        if ($tag -notmatch '(?i)\bname\s*=\s*["'']([^"'']*)["'']') { continue }
        $name  = [System.Net.WebUtility]::HtmlDecode($Matches[1])
        $value = ''
        if ($tag -match '(?i)\bvalue\s*=\s*["'']([^"'']*)["'']') { $value = [System.Net.WebUtility]::HtmlDecode($Matches[1]) }
        $fields[$name] = $value
    }
    return $fields
}

function Test-LoggedIn {
    try {
        $r = Invoke-WebRequest -Uri "$BaseUrl/restapi/personal/courses/cards/starred/v1?PageIndex=0&PageSize=1" -WebSession $script:Web `
             -UseBasicParsing -Headers @{ accept = 'application/json' } -MaximumRedirection 0 -ErrorAction Stop
        return ([string]$r.Content).TrimStart().StartsWith('{') -or ([string]$r.Content).TrimStart().StartsWith('[')
    } catch { return $false }
}

function Connect-Itslearning {
    $ws = New-Object Microsoft.PowerShell.Commands.WebRequestSession
    $ws.UserAgent = $UserAgent
    $script:Web = $ws

    if ($PSCmdlet.ParameterSetName -eq 'Cookie') {
        foreach ($pair in ($Cookie -replace '^\s*cookie:\s*', '') -split ';') {
            $kv = $pair.Trim() -split '=', 2
            if ($kv.Count -eq 2 -and $kv[0]) { $ws.Cookies.Add((New-Object System.Net.Cookie($kv[0], $kv[1], '/', $SiteHost))) }
        }
    } else {
        if (-not $script:Plain) {
            if ($Username) {
                $script:User = $Username
                if (-not $Password) { $Password = Read-Host "Kodeord for $Username" -AsSecureString }
                $script:Plain = (New-Object System.Management.Automation.PSCredential 'x', $Password).GetNetworkCredential().Password
            } elseif (Test-Path -LiteralPath $CredPath) {
                # Krypteret med DPAPI: kan kun læses af samme Windows-bruger på samme maskine
                $cred = Import-Clixml -LiteralPath $CredPath
                $script:User  = $cred.UserName
                $script:Plain = $cred.GetNetworkCredential().Password
            } else {
                throw 'Intet login. Angiv -Username, eller kør først: .\itscopy.ps1 -Site <site> -Setup'
            }
        }
        $ws.Cookies.Add((New-Object System.Net.Cookie('ShowNativeLogin', 'true', '/', $SiteHost)))
        $page = Invoke-WebRequest -Uri "$BaseUrl/index.aspx" -WebSession $ws -UseBasicParsing
        $form = Get-HiddenFields ([string]$page.Content)
        $form['__EVENTTARGET']   = '__Page'
        $form['__EVENTARGUMENT'] = 'NativeLoginButtonClicked'
        $form['ctl00$ContentPlaceHolder1$Username']      = $script:User
        $form['ctl00$ContentPlaceHolder1$Password']      = $script:Plain
        $form['ctl00$ContentPlaceHolder1$ChromebookApp'] = 'false'
        if (-not $form.Contains('ctl00$ContentPlaceHolder1$ErrorMessageForModern'))     { $form['ctl00$ContentPlaceHolder1$ErrorMessageForModern'] = '' }
        if (-not $form.Contains('ctl00$ContentPlaceHolder1$showNativeLoginValueField')) { $form['ctl00$ContentPlaceHolder1$showNativeLoginValueField'] = '' }
        $body = ($form.GetEnumerator() | ForEach-Object {
            [System.Net.WebUtility]::UrlEncode($_.Key) + '=' + [System.Net.WebUtility]::UrlEncode([string]$_.Value)
        }) -join '&'
        [void](Invoke-WebRequest -Uri "$BaseUrl/index.aspx" -Method Post -WebSession $ws -UseBasicParsing -Body $body `
               -ContentType 'application/x-www-form-urlencoded' -Headers @{ origin = $BaseUrl; referer = "$BaseUrl/" })
    }

    if (-not (Test-LoggedIn)) {
        throw 'Login fejlede (forkert brugernavn/kodeord, eller cookies udløbet).'
    }
}

#endregion

#region API (samme /restapi-kald som web-appen, med cookie-session)

function Invoke-Api([string]$Path, [string]$RawName) {
    $uri = if ($Path -match '^https?://') { $Path } else { "$BaseUrl$Path" }
    for ($attempt = 1; ; $attempt++) {
        try {
            $r = Invoke-WebRequest -Uri $uri -WebSession $script:Web -UseBasicParsing -Headers @{ accept = 'application/json'; referer = "$BaseUrl/" }
            $text = [string]$r.Content
            if (-not $text.TrimStart().StartsWith('{') -and -not $text.TrimStart().StartsWith('[')) { throw [System.Net.WebException]::new('Ikke-JSON svar (session udløbet?)') }
            if ($SaveRaw -and $RawName) {
                New-Dir $RawDir
                Set-Content -LiteralPath (Join-Path $RawDir "$RawName.json") -Value $text -Encoding UTF8
            }
            return ($text | ConvertFrom-Json)
        } catch {
            $status = Get-StatusCode $_
            if ($status -eq 404) { throw }
            if ($attempt -eq 1 -and $status -in 0, 401, 403 -and $PSCmdlet.ParameterSetName -eq 'Password') {
                Write-Verbose 'Logger ind igen'
                Connect-Itslearning; continue
            }
            if ($status -in 429, 500, 502, 503, 504 -and $attempt -lt 4) { Start-Sleep -Seconds (3 * $attempt); continue }
            throw
        }
    }
}

# Pagineret liste: { EntityArray, Total } eller et rent array
function Get-Paged([string]$Path, [string]$RawName) {
    $all  = New-Object System.Collections.Generic.List[object]
    $sep  = if ($Path.Contains('?')) { '&' } else { '?' }
    for ($page = 0; $page -lt 100; $page++) {
        $r = Invoke-Api "$Path$($sep)PageIndex=$page&PageSize=100" "$RawName-$page"
        if ($r -is [array]) { return $r }
        $batch = @(Get-Prop $r 'EntityArray', 'Items', 'Cards', 'Courses' | Where-Object { $null -ne $_ })
        foreach ($x in $batch) { $all.Add($x) }
        $total = Get-Prop $r 'Total', 'TotalCount'
        if ($batch.Count -eq 0 -or $null -eq $total -or $all.Count -ge [int]$total) { break }
    }
    return $all.ToArray()
}

function Get-Courses {
    $seen = @{}
    $list = New-Object System.Collections.Generic.List[object]
    # starred er det forsiden bruger; de øvrige er forsøg på at få ikke-stjernemarkerede rum med
    $paths = '/restapi/personal/courses/cards/starred/v1?SortBy=LastUpdated&isShowMore=false',
             '/restapi/personal/courses/cards/unstarred/v1?SortBy=LastUpdated&isShowMore=false',
             '/restapi/personal/courses/cards/v1?SortBy=LastUpdated&isShowMore=false'
    $i = 0
    foreach ($p in $paths) {
        $i++
        try { $items = @(Get-Paged $p "courses-$i") } catch { Write-Verbose "Kursusliste $p fejlede: $($_.Exception.Message)"; continue }
        foreach ($c in $items) {
            $id = Get-Prop $c 'CourseId', 'Id', 'LocationId'
            if ($id -and -not $seen.ContainsKey("$id")) {
                $seen["$id"] = $true
                $list.Add([pscustomobject]@{ CourseId = "$id"; Title = [string](Get-Prop $c 'Title', 'Name', 'CourseTitle', 'FriendlyName'); Raw = $c })
            }
        }
    }
    return $list.ToArray()
}

# Rummets rod-mappe: findes i navigationspanelet, ellers på rummets forside
function Get-RootFolderId([string]$Id) {
    try {
        $panel = Invoke-Api "/restapi/resources/navigation/panel/1/$Id/v1?pageId=content-map-page" "panel-$Id"
        $json  = $panel | ConvertTo-Json -Depth 20 -Compress
        if ($json -match '(?i)"(?:Root)?FolderId"\s*:\s*"?(\d+)') { return $Matches[1] }
        if ($json -match '(?i)FolderID=(\d+)')                     { return $Matches[1] }
    } catch { Write-Verbose "Navigationspanel for $Id fejlede: $($_.Exception.Message)" }

    foreach ($u in "$BaseUrl/Resources?LocationID=$Id&LocationType=1", "$BaseUrl/ContentArea/ContentArea.aspx?LocationID=$Id&LocationType=1") {
        try {
            $html = [string](Invoke-WebRequest -Uri $u -WebSession $script:Web -UseBasicParsing).Content
            if ($html -match '(?i)FolderID=(\d+)') { return $Matches[1] }
        } catch { }
    }
    return $null
}

#endregion

#region Content map -> elementer

# Ligner objektet et ressource-element (har både en titel og et id)?
function Test-ElementLike($o) {
    if ($o -isnot [psobject] -or $o -is [string] -or $o -is [ValueType]) { return $false }
    return ($null -ne (Get-Prop $o 'Title', 'Name', 'DisplayName')) -and
           ($null -ne (Get-Prop $o 'ElementId', 'Id', 'ResourceId', 'FolderId', 'LearningToolElementId', 'ItemId'))
}

function ConvertTo-Element($o) {
    $url   = [string](Get-Prop $o 'Url', 'ContentUrl', 'ElementUrl', 'Href', 'Link', 'NavigateUrl')
    $type  = [string](Get-Prop $o 'ElementType', 'Type', 'ResourceType', 'ItemType', 'Kind')
    $icon  = [string](Get-Prop $o 'IconUrl', 'Icon', 'IconName')
    $isFolder = ((Get-Prop $o 'IsFolder') -eq $true) -or $type -match '(?i)folder' -or
                $url -match '(?i)(ContentMap|Resources|Folder\w*\.aspx)\?FolderID=' -or $icon -match '(?i)/folder\.'
    $fid = $null
    if ($isFolder) {
        $fid = Get-Prop $o 'FolderId', 'ElementId', 'Id'
        if ($url -match '(?i)FolderID=(\d+)') { $fid = $Matches[1] }
    }
    [pscustomobject]@{
        Id       = [string](Get-Prop $o 'ElementId', 'Id', 'ResourceId', 'LearningToolElementId', 'ItemId', 'FolderId')
        Title    = [string](Get-Prop $o 'Title', 'Name', 'DisplayName')
        Type     = $type
        IsFolder = $isFolder
        FolderId = [string]$fid
        Url      = Get-AbsoluteUrl $url
        Raw      = $o
    }
}

# Finder elementer i et vilkårligt JSON-svar; går ikke ned i selve elementerne,
# undtagen den mappe vi står i (hvis svaret indeholder mappen selv med børn)
function Find-Elements($Node, [string]$CurrentFolderId) {
    if ($null -eq $Node -or $Node -is [string] -or $Node -is [ValueType]) { return }
    if ($Node -is [array]) { foreach ($x in $Node) { Find-Elements $x $CurrentFolderId }; return }
    if (Test-ElementLike $Node) {
        $e = ConvertTo-Element $Node
        if (-not ($e.IsFolder -and $e.FolderId -eq $CurrentFolderId)) { $e; return }
    }
    foreach ($p in $Node.PSObject.Properties) {
        if ($p.Value -is [array] -or ($p.Value -is [psobject] -and $p.Value -isnot [string] -and $p.Value -isnot [ValueType])) {
            Find-Elements $p.Value $CurrentFolderId
        }
    }
}

function Get-FolderItems([string]$Id) {
    $map = Invoke-Api "/restapi/resources/content/map/$Id/v1" "map-$Id"
    return @(Find-Elements $map $Id)
}

#endregion

#region Åbn element og hent fil

function Get-Links([string]$Html, $BaseUri, [string]$Pattern) {
    foreach ($m in [regex]::Matches($Html, $Pattern)) {
        $href = [System.Net.WebUtility]::HtmlDecode($m.Groups[1].Value).Trim()
        if (-not $href -or $href -match '^(#|javascript:|mailto:|data:)') { continue }
        Get-AbsoluteUrl $href $BaseUri
    }
}

function Get-WopiDownload([string]$Html) {
    $tok = [regex]::Match($Html, "(?i)accessTokenInput\.value\s*=\s*['""]([^'""]+)['""]")
    $src = [regex]::Match($Html, '(?i)WOPISrc(?:=|\\x253d|%3d)([^&''"\\]+(?:\\x25[0-9a-f]{2}[^&''"\\]*)*)')
    if (-not $tok.Success -or -not $src.Success) { return $null }
    # WOPISrc står JS- og URL-kodet (fx https\x253a\x252f\x252f...)
    $u = [regex]::Replace($src.Groups[1].Value, '(?i)\\x([0-9a-f]{2})', { param($m) [string][char][Convert]::ToInt32($m.Groups[1].Value, 16) })
    for ($i = 0; $i -lt 3 -and $u -match '%[0-9a-fA-F]{2}'; $i++) { $u = [uri]::UnescapeDataString($u) }
    if (-not (Test-ItslHost $u)) { return $null }
    $q = 'access_token=' + [uri]::EscapeDataString($tok.Groups[1].Value)
    $name = $null
    try { $name = (Invoke-RestMethod -Uri "$($u)?$q" -UseBasicParsing).BaseFileName } catch { }   # CheckFileInfo
    return @{ Url = "$u/contents?$q"; FileName = $name }
}

# Afleveringer: siden har fillister, FileListControl({indstillinger}) efterfulgt af initialize([filer]).
# Adressen laves som sidens egen Hent-knap: DownloadEndpointUrl med filens signedFileRepoId.
# Mappenavne og nummerering skal passe med Attachments.cs i programmet.
function Get-Attachments([string]$Html, [string]$PageUrl) {
    if ($Html -notmatch 'FileListControl') { return }
    $sections = @{ Answer = 'Aflevering'; Introduction = 'Opgavefiler'; AssessmentOrFeedback = 'Feedback' }
    foreach ($m in [regex]::Matches($Html, '\.initialize\(\s*(?=\[)')) {
        $before   = $Html.Substring(0, $m.Index)
        $endpoint = [regex]::Matches($before, '"DownloadEndpointUrl"\s*:\s*("(?:[^"\\]|\\.)*")') | Select-Object -Last 1
        if (-not $endpoint) { continue }
        $sec     = [regex]::Matches($before, 'id="[^"]*_(\w+?)SectionContent"') | Select-Object -Last 1
        $section = if ($sec -and $sections.ContainsKey($sec.Groups[1].Value)) { $sections[$sec.Groups[1].Value] } else { 'Filer' }

        # Find slutningen af listen (klammer inde i tekster tæller ikke)
        $start = $m.Index + $m.Length
        $depth = 0; $end = -1
        foreach ($t in [regex]::Matches($Html.Substring($start), '"(?:[^"\\]|\\.)*"|[\[\]]')) {
            if ($t.Value -eq '[') { $depth++ }
            elseif ($t.Value -eq ']') { $depth--; if ($depth -eq 0) { $end = $t.Index; break } }
        }
        if ($end -lt 0) { continue }
        try {
            $template = ConvertFrom-Json ('{"u":' + $endpoint.Groups[1].Value + '}')
            $files    = ConvertFrom-Json ('{"f":' + $Html.Substring($start, $end + 1) + '}')
        } catch { continue }
        foreach ($f in $files.f) {
            $id = $f.Metadata.signedFileRepoId
            if (-not $f.Name -or -not $id) { continue }   # fx filer i Google Drive
            [pscustomobject]@{
                Section = $section
                Name    = $f.Name
                Url     = [uri]::new([uri]$PageUrl, $template.u.Replace('{fileRepoId}', [uri]::EscapeDataString($id))).AbsoluteUri
                Path    = $null
            }
        }
    }
}

# Hvor filerne lægges, når siden gemmes som $PagePath (.url). Ens navne får (2), (3) ...
function Set-AttachmentPaths($Files, [string]$PagePath) {
    $root = Join-Path (Split-Path $PagePath) ([IO.Path]::GetFileNameWithoutExtension($PagePath))
    $used = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
    foreach ($f in $Files) {
        $ext  = Get-Extension $null ("https://x/" + [uri]::EscapeDataString($f.Name))
        $base = $f.Name
        if ($ext) { $base = $base.Substring(0, $base.Length - $ext.Length) }
        $base = Get-SafeName $base
        $path = Join-Path (Join-Path $root $f.Section) ($base + $ext)
        for ($i = 2; -not $used.Add($path); $i++) { $path = Join-Path (Join-Path $root $f.Section) ("$base ($i)" + $ext) }
        $f.Path = $path
        $f
    }
}

# Er en gemt side en aflevering, hvor nogle af filerne ikke ligger på computeren?
function Test-AttachmentsMissing([string]$PagePath) {
    $html = [IO.Path]::ChangeExtension($PagePath, '.html')
    if ($PagePath -notlike '*.url' -or -not (Test-Path -LiteralPath $html)) { return $false }
    $files = @(Get-Attachments ([IO.File]::ReadAllText($html)) 'https://itslearning.com/')
    return @(Set-AttachmentPaths $files $PagePath | Where-Object { -not (Test-Path -LiteralPath $_.Path) }).Count -gt 0
}

function Save-Attachment($File) {
    New-Dir (Split-Path $File.Path)
    $tmp = "$($File.Path).itscopy.part"
    try {
        $resp = Invoke-WebRequest -Uri $File.Url -WebSession $script:Web -OutFile $tmp -PassThru -UseBasicParsing
        if ((Get-Header $resp 'Content-Type') -like 'text/html*' -and $File.Name -notmatch '\.html?$' -and
            "$(Get-Header $resp 'Content-Disposition')" -notmatch '(?i)(attachment|filename)') {
            throw "Filen '$($File.Name)' i afleveringen kunne ikke hentes."
        }
        Move-Item -LiteralPath $tmp -Destination $File.Path -Force
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    }
}

# Svarer til at klikke "Åbn"/"Download": følger iframes (op til 4 niveauer) til fil-linket
function Resolve-Element([string]$Url) {
    $result = @{ DownloadUrl = $null; Html = $null; FinalUrl = $Url; FileName = $null; Attachments = @() }
    $next   = $Url
    for ($i = 0; $i -lt 4 -and $next; $i++) {
        $resp  = Invoke-WebRequest -Uri $next -WebSession $script:Web -UseBasicParsing -MaximumRedirection 10
        $final = Get-ResponseUri $resp
        if (-not $final) { $final = $next }
        if ($i -eq 0) { $result.FinalUrl = "$final" }
        if (-not (Test-ItslHost "$final")) { break }   # eksternt link

        $ct = Get-Header $resp 'Content-Type'
        if ($ct -and $ct -notlike 'text/html*') { $result.DownloadUrl = "$final"; break }

        $html = [string]$resp.Content
        $result.Html = $html

        $result.Attachments = @(Get-Attachments $html "$final")
        if ($result.Attachments.Count -gt 0) { break }

        $links = @(Get-Links $html $final '(?i)(?:href|src|data-url|data-download-url)\s*=\s*["'']([^"'']+)["'']' |
                   Where-Object { (Test-ItslHost $_) -and $_ -notmatch '(?i)(cdn\.itslearning|\.(js|css|svg|woff2?)(\?|$))' })
        # JSON-indlejrede links (fx "DownloadUrl":"https:\/\/filecache...")
        foreach ($m in [regex]::Matches($html, '(?i)"[^"]*(?:download|file)[^"]*url"\s*:\s*"(https?:[^"]+)"')) {
            $links += ($m.Groups[1].Value -replace '\\/', '/' -replace '\\u0026', '&')
        }
        # Inline filecache-links er billeder på siden (fx profilbilledet i topmenuen), ikke filen
        $dl = $links | Where-Object {
            $_ -match '(?i)(filecache\.itslearning|isDownloadRequest=1|download\.aspx|/download|downloadredirect|forcedownload)' -and
            $_ -notmatch '(?i)(isDownloadRequest=0|response-content-disposition=inline)'
        } | Select-Object -First 1
        if ($dl) { $result.DownloadUrl = $dl; break }

        # Office-filer (pptx/docx/xlsx) vises via Office Online (WOPI); filen ligger på <WOPISrc>/contents
        $wopi = Get-WopiDownload $html
        if ($wopi) { $result.DownloadUrl = $wopi.Url; $result.FileName = $wopi.FileName; break }

        $next = Get-Links $html $final '(?i)<iframe[^>]+src\s*=\s*["'']([^"'']+)["'']' |
                Where-Object { Test-ItslHost $_ } | Select-Object -First 1
    }
    return $result
}

function Get-Extension([string]$ContentDisposition, $Uri) {
    $name = $null
    if ($ContentDisposition -match "filename\*\s*=\s*[^']*''([^;]+)") { $name = [uri]::UnescapeDataString($Matches[1].Trim('" ')) }
    elseif ($ContentDisposition -match 'filename\s*=\s*"?([^";]+)"?') { $name = $Matches[1] }
    elseif ($Uri) { $name = [uri]::UnescapeDataString(([uri]"$Uri").Segments[-1]) }
    if (-not $name) { return '' }
    $ext = [IO.Path]::GetExtension($name)
    if ($ext -match '^\.[A-Za-z0-9]{1,8}$') { return $ext.ToLowerInvariant() }
    return ''
}

function Save-Download([string]$Url, [string]$Dir, $Element, [string]$FileName) {
    $tmp = Join-Path $Dir ('.itscopy-' + [guid]::NewGuid().ToString('N') + '.part')
    try {
        $resp = Invoke-WebRequest -Uri $Url -WebSession $script:Web -OutFile $tmp -PassThru -UseBasicParsing
        $cd   = Get-Header $resp 'Content-Disposition'
        # HTML er kun en fejl-/login-side, hvis det ikke tydeligt er sendt som en fil (fx en uploadet .html-fil)
        if ((Get-Header $resp 'Content-Type') -like 'text/html*' -and
            "$cd" -notmatch '(?i)(attachment|filename)' -and
            $Url -notmatch '(?i)(downloadredirect|isDownloadRequest=1|/contents\?access_token=)') { return $null }
        # Navnet tages fra titlen (korrekt æøå), endelsen fra serveren
        $ext  = Get-Extension $cd (Get-ResponseUri $resp)
        if (-not $ext -and $FileName) { $ext = Get-Extension "filename=$FileName" $null }
        if (-not $ext) { $ext = Get-Extension $null $Url }
        if (-not $ext) { $ext = Get-Extension "filename=$($Element.Title)" $null }
        $base = $Element.Title
        if ($ext -and $base.EndsWith($ext, [StringComparison]::OrdinalIgnoreCase)) { $base = $base.Substring(0, $base.Length - $ext.Length) }
        $target = Get-TargetPath $Dir (Get-SafeName $base) $ext $Element.Id
        Move-Item -LiteralPath $tmp -Destination $target -Force
        return $target
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    }
}

function Save-Page([string]$Dir, $Element, $Resolved) {
    $target = Get-TargetPath $Dir (Get-SafeName $Element.Title) '.url' $Element.Id
    # Afleveringens filer hentes før siden gemmes, så den ikke tæller som hentet, hvis en fil fejler
    foreach ($f in @(Set-AttachmentPaths $Resolved.Attachments $target)) {
        Save-Attachment $f
        $script:Stats.Files++
        Write-Host "      + $($f.Section)\$(Split-Path $f.Path -Leaf)" -ForegroundColor Green
        $rel = Get-RelativePath $f.Path
        Add-History 'fil' ([pscustomobject]@{ Folder = Split-Path $rel; Title = $f.Name; SavedAs = $rel; Url = $Element.Url }) $f.Path
    }
    Set-Content -LiteralPath $target -Encoding ASCII -Value "[InternetShortcut]`r`nURL=$($Resolved.FinalUrl)"
    if ($Resolved.Html -and (Test-ItslHost $Resolved.FinalUrl)) {
        Set-Content -LiteralPath ([IO.Path]::ChangeExtension($target, '.html')) -Encoding UTF8 -Value $Resolved.Html
    }
    return $target
}

#endregion

#region Gennemgang

function Save-Element($Element, [string]$Dir, [int]$Depth, $Log) {
    $indent = '  ' * $Depth
    $key    = "$($Element.Id)|$($Element.Url)"
    $entry  = [ordered]@{ Folder = Get-RelativePath $Dir; Id = $Element.Id; Title = $Element.Title; Type = $Element.Type; Url = $Element.Url; SavedAs = $null }
    $Log.Add([pscustomobject]$entry)

    if ($ListOnly) { Write-Host "$indent- $($Element.Title) [$($Element.Type)]"; return }

    if (-not $Element.Url) {
        Write-Warning "$indent  '$($Element.Title)' har ingen URL - springes over (se _raw\ med -SaveRaw)"
        return
    }
    if (-not $Force -and $script:Manifest.ContainsKey($key) -and (Test-Path -LiteralPath (Join-Path $OutputDir $script:Manifest[$key])) -and
        -not (Test-AttachmentsMissing (Join-Path $OutputDir $script:Manifest[$key]))) {
        $entry.SavedAs = $script:Manifest[$key]
        $script:Stats.Skipped++
        Write-Host "$indent= $($Element.Title)" -ForegroundColor DarkGray
        return
    }

    New-Dir $Dir
    try {
        $resolved = Resolve-Element $Element.Url
        $path = $null
        if ($resolved.DownloadUrl) { $path = Save-Download $resolved.DownloadUrl $Dir $Element $resolved.FileName }
        if ($path) {
            $kind = 'fil'
            $script:Stats.Files++
            Write-Host "$indent+ $(Split-Path $path -Leaf)" -ForegroundColor Green
        } else {
            $kind = 'side/link'
            $path = Save-Page $Dir $Element $resolved
            $script:Stats.Pages++
            Write-Host "$indent~ $($Element.Title) (side/link)" -ForegroundColor Yellow
        }
        $rel = Get-RelativePath $path
        $script:Manifest[$key] = $rel
        $entry.SavedAs = $rel
        Add-History $kind $entry $path
    } catch {
        Write-Warning "$indent  Fejl ved '$($Element.Title)': $($_.Exception.Message)"
        $script:Failed.Add([pscustomobject]@{ Folder = Get-RelativePath $Dir; Title = $Element.Title; Url = $Element.Url; Error = $_.Exception.Message })
    }
    if ($DelayMs -gt 0) { Start-Sleep -Milliseconds $DelayMs }
}

function Copy-Folder([string]$Id, [string]$Dir, [int]$Depth, $Log) {
    if (-not $script:Visited.Add($Id)) { return }
    foreach ($e in (Get-FolderItems $Id)) {
        if ($e.IsFolder -and $e.FolderId) {
            Write-Host "$('  ' * $Depth)[$($e.Title)]" -ForegroundColor Cyan
            Copy-Folder $e.FolderId (Join-Path $Dir (Get-SafeName $e.Title)) ($Depth + 1) $Log
        } else {
            Save-Element $e $Dir $Depth $Log
        }
    }
}

function Copy-Root([string]$Title, [string]$RootFolderId) {
    $name = Get-SafeName $Title
    $dir  = Join-Path $OutputDir $name
    Write-Host ''
    Write-Host "=== $Title ===" -ForegroundColor Magenta
    $log = New-Object System.Collections.Generic.List[object]
    try {
        Copy-Folder $RootFolderId $dir 1 $log
    } catch {
        Write-Warning "Kunne ikke gennemgå '$Title': $($_.Exception.Message)"
        $script:Failed.Add([pscustomobject]@{ Folder = $name; Title = '(hele rummet)'; Url = $null; Error = $_.Exception.Message })
    }
    if (-not $ListOnly) {
        New-Dir $dir
        Save-Json $log.ToArray() (Join-Path $dir '_resources.json')
        Save-Json $script:Manifest $ManifestPath
    }
}

#endregion

#region Main

New-Dir $OutputDir
if (Test-Path -LiteralPath $ManifestPath) {
    $m = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $m.PSObject.Properties) { $script:Manifest[$p.Name] = [string]$p.Value }
}

if ($Setup) {
    $user = $Username
    if (-not $user) { $user = Read-Host 'itslearning-brugernavn' }
    $secure = Read-Host "Kodeord for $user" -AsSecureString
    $script:User  = $user
    $script:Plain = (New-Object System.Management.Automation.PSCredential 'x', $secure).GetNetworkCredential().Password

    Write-Host "Tester login på $BaseUrl ..."
    Connect-Itslearning
    New-Dir (Split-Path $CredPath)
    New-Object System.Management.Automation.PSCredential $user, $secure | Export-Clixml -LiteralPath $CredPath
    Write-Host "Login virker og er gemt krypteret i $CredPath" -ForegroundColor Green

    $quote = { param($s) "'" + ($s -replace "'", "''") + "'" }
    $cmd = "& $(& $quote $PSCommandPath) -Site $(& $quote $Site) -OutputDir $(& $quote $OutputDir)"
    foreach ($p in 'Course', 'CourseId', 'FolderId') {
        $v = Get-Variable -Name $p -ValueOnly
        if ($v) { $cmd += " -$p " + (($v | ForEach-Object { & $quote $_ }) -join ',') }
    }
    $action    = New-ScheduledTaskAction -Execute (Get-Process -Id $PID).Path -WorkingDirectory (Split-Path $PSCommandPath) `
                 -Argument "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -Command `"$cmd`""
    $trigger   = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(5) -RepetitionInterval (New-TimeSpan -Hours $EveryHours)
    $settings  = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
                 -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6)
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal `
        -Description "Henter nyt fra $BaseUrl til $OutputDir" -Force | Out-Null

    Write-Host "Planlagt opgave '$TaskName' kører hver $EveryHours. time (første gang om 5 min, når du er logget ind)." -ForegroundColor Green
    Write-Host "  Kør nu:   Start-ScheduledTask $TaskName"
    Write-Host "  Fjern:    .\itscopy.ps1 -RemoveSetup"
    return
}

New-Dir $LogDir
$runLog = Join-Path $LogDir ('itscopy_{0:yyyy-MM-dd_HHmmss}.log' -f (Get-Date))
Start-Transcript -LiteralPath $runLog | Out-Null
try {
    Write-Host "Logger ind på $BaseUrl ..."
    Connect-Itslearning
    Write-Host 'Logget ind.' -ForegroundColor Green

    if ($FolderId) {
        foreach ($f in $FolderId) { Copy-Root "Mappe $f" $f }
    } else {
        if ($CourseId) { $courses = @($CourseId | ForEach-Object { [pscustomobject]@{ CourseId = $_; Title = "Rum $_"; Raw = $null } }) }
        else           { $courses = @(Get-Courses) }
        if ($Course) {
            $courses = @($courses | Where-Object { $t = $_.Title; @($Course | Where-Object { $t -like $_ }).Count -gt 0 })
        }
        Write-Host "Fandt $($courses.Count) rum. Gemmer i $OutputDir"
        Save-Json $courses (Join-Path $OutputDir 'courses.json')

        $names = @{}
        foreach ($c in $courses) {
            $title = if ($c.Title) { $c.Title } else { "Rum $($c.CourseId)" }
            if ($names.ContainsKey($title)) { $title = "$title ($($c.CourseId))" }
            $names[$title] = $true
            $root = Get-RootFolderId $c.CourseId
            if (-not $root) {
                Write-Warning "Fandt ikke ressource-mappen for '$title' ($($c.CourseId)). Prøv -FolderId <id> fra Resources/ContentMap?FolderID=..."
                $script:Failed.Add([pscustomobject]@{ Folder = $title; Title = '(rodmappe ikke fundet)'; Url = $null; Error = 'Ingen FolderID' })
                continue
            }
            Copy-Root $title $root
        }
    }

    Write-Host ''
    if ($ListOnly) {
        Write-Host 'Færdig (kun visning, intet hentet).'
    } else {
        Write-Host ("Færdig: {0} filer, {1} sider/links, {2} sprunget over, {3} fejl." -f
            $script:Stats.Files, $script:Stats.Pages, $script:Stats.Skipped, $script:Failed.Count) -ForegroundColor Green
        Write-Host "Liste over alt hentet: $HistoryPath"
    }
    if ($script:Failed.Count -gt 0) {
        $failPath = Join-Path $OutputDir '_fejl.json'
        Save-Json $script:Failed.ToArray() $failPath
        Write-Host "Fejl er gemt i $failPath" -ForegroundColor Yellow
    }
} finally {
    Stop-Transcript | Out-Null
    Write-Host "Log: $runLog"
}

#endregion
