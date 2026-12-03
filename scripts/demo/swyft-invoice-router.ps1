<#
.SYNOPSIS
    Builds the "4. Invoice Router" demo workflow (a Router step with three named lines) in one project, as DRAFTS only. DEVELOPMENT ONLY.
.DESCRIPTION
    File: scripts/demo/swyft-invoice-router.ps1 (build-router-step, queue step 17.1a). PowerShell 5.1 compatible.

    Everything is created through the platform's own HTTP routes, as a fixed test user (or any project member allowed to author)
    holding a dev token from POST /api/v1/dev-auth/token (Development hosts only). It never writes SQL, never publishes, and is
    idempotent: anything that already exists by name in the project is found and skipped.

    What it makes (in -ProjectId):
      1. Agent "Invoice triage": a DRAFT from the Classifier / Router starter template (skipped when an agent of that name exists).
      2. Workflow "4. Invoice Router" with ONE saved DRAFT version (skipped when the workflow already has a version):
           Extract invoice  ->  Router "Invoice triage"  -- "Price-mismatch" -> Human approval -> End
                                                         -- "Missing-PO"      -> Send email      -> End   (the fallback line)
                                                         -- "Ready-to-pay"    -> Add to queue    -> End
         Line names are written with dashes because the Router contract allows only letters, digits, dots, dashes and underscores in a
         line name (no spaces); the readable titles are on the step names.
         "Extract invoice" pins an existing extractor agent of the project (an agent whose name contains "extract" and that has a
         Published version) when there is one; otherwise it is a documented stand-in (a Transform Data step that shapes the
         invoice fields from the run input), to be swapped for a real extractor in Workflow Studio.
    What it reuses (read through the platform's read routes, and printed): the project's work queue (the one named by -QueueName,
    else the only/first queue; one is created only when the project has none), and a sending mailbox connection that is linked
    to the project with the Send email permission and approved. Nothing is reused or created for assets.

    Run input: the workflow reads a work-queue item, the same shape the "2. Performer" reads - {"payload": {invoiceNumber, vendor,
    vendorCode, poNumber, lines, amount, currency, pdfArtifactId?}}. The extractor gets the PDF through documentRef (optional, as in
    the Performer) and continues on failure; the Router reads the whole queue item ({{input.payload}}), so it decides even when no
    PDF is attached. To try it by hand, start a run with {"payload": <the content of an item in "Swyft Demo invoices">}.

    Reading invoices: the workflow gets its own input queue (-InputQueueName, default "Swyft Router invoices") with a Queue trigger,
    so each item there starts one run - a separate queue, so the Performer's "Swyft Demo invoices" are never split between two
    workflows. -FeedInvoices N copies the newest N invoice items from -SourceQueueName into it (feed only after the new version is
    promoted). "Ready-to-pay" goes to its own queue (-QueueName, created when missing), never to the exceptions queue that starts
    the Exception Resolver.

    What it does NOT do (it prints these as manual steps): publish the agent version or the workflow (the tenant setting "Require a
    second person" is on, so a DIFFERENT person than the one who made them must publish), link and approve a sending mailbox
    connection, and give the approver role to the person who should decide price mismatches.
.PARAMETER BaseUrl
    The Platform API base address, for example http://localhost:7390. Required. Never the owner's services.
.PARAMETER ProjectId
    The project (a GUID) the agent and workflow are created in. The caller must be a member or tenant Admin.
.PARAMETER TenantId
    The tenant the dev token is issued for. Default: Test Main (33333333-3333-3333-3333-000000000001).
.PARAMETER UserId
    The user the dev token is issued for. Default: Test Main Admin (44444444-4444-4444-4444-000000000001).
.PARAMETER PublisherHint
    Text printed as the suggested second person. Default: "Test Main Admin Approver (44444444-4444-4444-4444-000000000008)".
.PARAMETER QueueName
    Name of the project queue to reuse or, when the project has no queue at all, create. Default: ready-to-pay-<first 8 characters of the project id> (queue names are unique across the tenant).
.PARAMETER AllowRemote
    Required to use a -BaseUrl that is not this machine (localhost, 127.0.0.1 or ::1). Without it the script refuses, so a dev token is never sent to a remote host by mistake.
.PARAMETER NotifyEmail
    The address the "Missing-PO" email goes to. Default: ap-team@demo.local.
.PARAMETER SaveNewDraft
    Save the graph as a new draft version even when the workflow already has versions (used to replace an older demo graph).
.EXAMPLE
    .\scripts\demo\swyft-invoice-router.ps1 -BaseUrl http://localhost:7390 -ProjectId 00000000-0000-0000-0000-000000000000
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BaseUrl,
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Guid]$TenantId = [Guid]'33333333-3333-3333-3333-000000000001',
    [Guid]$UserId = [Guid]'44444444-4444-4444-4444-000000000001',
    [string]$PublisherHint = 'Test Main Admin Approver (44444444-4444-4444-4444-000000000008)',
    [string]$QueueName = '',
    [string]$NotifyEmail = 'ap-team@demo.local',
    [switch]$AllowRemote,
    [switch]$SaveNewDraft,
    [string]$WorkflowName = '5. Invoice Router',
    [string]$InputQueueName = 'Swyft Router invoices',
    [string]$SourceQueueName = 'Swyft Demo invoices',
    [int]$FeedInvoices = 0
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Refuse a non-loopback base address unless -AllowRemote was passed (the script sends a dev token and writes drafts).
$baseUri = $null
if (-not [Uri]::TryCreate($BaseUrl, [UriKind]::Absolute, [ref]$baseUri)) { throw "BaseUrl '$BaseUrl' is not an absolute address." }
if (-not $AllowRemote -and @('localhost', '127.0.0.1', '[::1]', '::1') -notcontains $baseUri.Host) {
    throw "BaseUrl host '$($baseUri.Host)' is not this machine. Pass -AllowRemote only if you really mean to build the demo on another host."
}

$queueNameGiven = [bool]$QueueName
if (-not $QueueName) { $QueueName = 'ready-to-pay-' + "$ProjectId".Substring(0, 8) }
$AgentName    = 'Invoice triage'
$script:Reused  = New-Object System.Collections.Generic.List[string]
$script:Created = New-Object System.Collections.Generic.List[string]
$script:Manual  = New-Object System.Collections.Generic.List[string]
$script:Token   = $null

# Prints a progress line with a common prefix.
function Write-Step {
    param([string]$Message)
    Write-Host "[invoice-router] $Message"
}

# Calls one platform route and returns the parsed JSON (or $null for an empty answer). Throws a plain message with the status
# code and the problem title on an error; never prints the token.
# Steps: build the request with the bearer token, send JSON bodies as UTF-8, on a web error read the response body for its "title".
function Invoke-Api {
    param([string]$Method, [string]$Path, $Body = $null, [int[]]$AcceptStatus = @())
    $uri = $BaseUrl.TrimEnd('/') + $Path
    $headers = @{}
    if ($script:Token) { $headers['Authorization'] = "Bearer $($script:Token)" }
    $args2 = @{ Method = $Method; Uri = $uri; Headers = $headers; UseBasicParsing = $true; TimeoutSec = 60 }
    if ($null -ne $Body) {
        $args2['ContentType'] = 'application/json; charset=utf-8'
        $args2['Body'] = [System.Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 20 -Compress))
    }
    try {
        $resp = Invoke-WebRequest @args2
        if ([string]::IsNullOrWhiteSpace($resp.Content)) { return $null }
        return ($resp.Content | ConvertFrom-Json)
    } catch [System.Net.WebException] {
        $r = $_.Exception.Response
        if ($null -eq $r) { throw "$Method $Path failed: $($_.Exception.Message)" }
        $status = [int]$r.StatusCode
        $text = ''
        try { $text = (New-Object System.IO.StreamReader($r.GetResponseStream())).ReadToEnd() } catch { }
        if ($AcceptStatus -contains $status) { return [pscustomobject]@{ httpStatus = $status; body = $text } }
        $title = $text
        try { $p = $text | ConvertFrom-Json; if ($p.PSObject.Properties['title']) { $title = $p.title } } catch { }
        throw "$Method $Path failed with HTTP ${status}: $title"
    }
}

# Returns the items of a list answer whether the route answers an array or a { items } page.
function Get-Items {
    param($Result)
    if ($null -eq $Result) { return @() }
    if ($Result -is [System.Management.Automation.PSCustomObject] -and $Result.PSObject.Properties['items']) { return @($Result.items) }
    return @($Result)
}

# Reads one property of an object, or $null when it is missing (strict mode safe).
function Get-Prop {
    param($Object, [string]$Name)
    if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { return $Object.$Name }
    return $null
}

# Step 0: a dev token for the fixed user. The route exists on Development hosts only (404 elsewhere).
Write-Step "Signing in as user $UserId in tenant $TenantId on $BaseUrl"
$tokenAnswer = Invoke-Api -Method POST -Path '/api/v1/dev-auth/token' -Body @{ userId = "$UserId"; tenantId = "$TenantId" }
$script:Token = $tokenAnswer.accessToken
if (-not $script:Token) { throw 'The dev token route returned no accessToken.' }

# Step 1: the project must be reachable by this user (the platform answers one 404 for missing and unreachable).
$projects = @(Get-Items (Invoke-Api -Method GET -Path '/api/v1/projects'))
$project = @($projects | Where-Object { "$($_.projectId)" -eq "$ProjectId" -or "$(Get-Prop $_ 'id')" -eq "$ProjectId" }) | Select-Object -First 1
if ($null -eq $project) { throw "Project $ProjectId is not reachable by this user (missing, archived or not a member)." }
Write-Step "Project: $(Get-Prop $project 'name') ($ProjectId)"

# Step 2: the agent "Invoice triage" (Classifier / Router template), reused by name or made as a draft.
$agents = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/agents?projectId=$ProjectId&pageSize=200"))
$triage = @($agents | Where-Object { $_.name -eq $AgentName -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" -and -not (Get-Prop $_ 'archivedAt') }) | Select-Object -First 1
if ($null -ne $triage) {
    $script:Reused.Add("agent '$AgentName' ($($triage.agentId))")
} else {
    Write-Step "Creating agent '$AgentName' from the classifier-router template (a draft)"
    $made = Invoke-Api -Method POST -Path '/api/v1/agent-templates/classifier-router/use' -Body @{ name = $AgentName; projectId = "$ProjectId" }
    $script:Created.Add("agent '$AgentName' ($($made.agentId)), draft version $($made.draftVersionId)")
    $agents = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/agents?projectId=$ProjectId&pageSize=200"))
    $triage = @($agents | Where-Object { $_.name -eq $AgentName -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" }) | Select-Object -First 1
    if ($null -eq $triage) { throw "The agent '$AgentName' was created but is not listed in the project." }
}
$triageVersion = Get-Prop $triage 'latestPublishedVersionId'
$triagePublished = [bool]$triageVersion
if (-not $triageVersion) { $triageVersion = Get-Prop $triage 'draftVersionId' }
if (-not $triageVersion) { throw "The agent '$AgentName' has neither a published nor a draft version." }
if (-not $triagePublished) {
    $script:Manual.Add("PUBLISH agent '$AgentName' (draft version $triageVersion): Agent Hub > Agents > $AgentName > Publish. A second person must do it ('Require a second person' is on): $PublisherHint, not the person who made it.")
}

# Step 3: the extractor. Reuse a project agent whose name contains "extract" and has a Published version; otherwise a stand-in.
$standInNote = $null
$extractor = @($agents | Where-Object { $_.name -match '(?i)extract' -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" -and (Get-Prop $_ 'latestPublishedVersionId') -and -not (Get-Prop $_ 'archivedAt') }) | Select-Object -First 1
if ($null -ne $extractor) {
    $script:Reused.Add("extractor agent '$($extractor.name)' (version $($extractor.latestPublishedVersionId)), pinned in the Extract invoice step")
    $extractNode = @{
        nodeId = 'extract'; nodeType = 'agent.invoke'; displayName = 'Extract invoice'
        # Same wiring as the "2. Performer": the PDF of the queue item, optional, and the run goes on if extraction fails.
        properties = @{ AgentId = "$($extractor.agentId)"; AgentVersionId = "$($extractor.latestPublishedVersionId)"; InputBindings = '{"documentRef":{"$optional":"{{input.payload.pdfArtifactId}}"}}'; ContinueOnFailure = 'true' }
    }
} else {
    $standInNote = ("stand-in 'Extract invoice' step (Transform Data: shapes invoiceNumber, supplier, amount, poNumber and poPrice from the run input)")
    $script:Manual.Add("EXTRACTOR: no extractor agent with a Published version exists in the project, so 'Extract invoice' is a Transform Data stand-in reading invoiceNumber, vendor, amount and poNumber from the queue item (input.payload). Replace it in Workflow Studio with an Agent step pinning your extractor (for example one made from the Document Extractor template).")
    $extractNode = @{
        nodeId = 'extract'; nodeType = 'transform.set'; displayName = 'Extract invoice'
        properties = @{
            Mode   = 'replace'
            Fields = "invoiceNumber = {{input.payload.invoiceNumber}}`nvendor = {{input.payload.vendor}}`namount = {{input.payload.amount}}`npoNumber = {{input.payload.poNumber}}"
        }
    }
}

# Step 4: the work queue of the project (reuse; create one only when the project has none).
$queues = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/queues?projectId=$ProjectId") | Where-Object { "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" })
$queue = @($queues | Where-Object { $_.name -eq $QueueName }) | Select-Object -First 1
if ($null -eq $queue -and $queues.Count -gt 0 -and -not $queueNameGiven) { $queue = $queues | Select-Object -First 1 }
if ($null -ne $queue) {
    $script:Reused.Add("work queue '$($queue.name)' ($($queue.queueId))")
} else {
    Write-Step "No queue named '$QueueName' to reuse; creating it"
    $q = Invoke-Api -Method POST -Path '/api/v1/queues' -Body @{ name = $QueueName; maxRetries = 0; projectId = "$ProjectId" }
    $script:Created.Add("work queue '$QueueName' ($($q.queueId))")
    $queue = [pscustomobject]@{ name = $QueueName; queueId = $q.queueId }
}

# Step 5: a sending mailbox connection linked to the project with the Send email permission and approved.
$mailConnection = $null
try {
    $links = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/projects/$ProjectId/connection-links"))
    $mailLink = @($links | Where-Object { $_.status -eq 'Approved' -and (Get-Prop $_ 'allowSend') -eq $true }) | Select-Object -First 1
    if ($null -ne $mailLink) { $mailConnection = $mailLink.connection }
} catch { Write-Step "Could not read the project's connection links ($($_.Exception.Message)); treating as none." }
$emptyGuid = '00000000-0000-0000-0000-000000000000'
if ($null -ne $mailConnection) {
    $script:Reused.Add("sending mailbox connection '$($mailConnection.name)' ($($mailConnection.id)), approved with Send email for this project")
    $mailConnectionId = "$($mailConnection.id)"
} else {
    $mailConnectionId = $emptyGuid
    $script:Manual.Add("SEND EMAIL: no approved sending mailbox connection is linked to the project. The 'Missing-PO' email step holds an empty connection id. Create or pick a mailbox connection (Connections), link it to this project with the Send email permission, get the link approved by a second person, then pick it in the step in Workflow Studio.")
}

# Step 6: the workflow (reuse by name in the project; save ONE draft version when it has none).
$workflows = @(Get-Items (Invoke-Api -Method GET -Path '/api/v1/workflows') | Where-Object { $_.name -eq $WorkflowName -and "$(Get-Prop $_ 'projectId')" -eq "$ProjectId" })
if ($workflows.Count -gt 0) {
    $workflowId = "$($workflows[0].workflowId)"
    $script:Reused.Add("workflow '$WorkflowName' ($workflowId)")
} else {
    $w = Invoke-Api -Method POST -Path '/api/v1/workflows' -Body @{ name = $WorkflowName; description = 'Router demo: extract an invoice, let an agent pick one of three named lines, with a fallback.'; projectId = "$ProjectId"; createdBy = "$UserId" }
    $workflowId = "$($w.workflowId)"
    $script:Created.Add("workflow '$WorkflowName' ($workflowId)")
}
$versions = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/versions"))
$versionId = $null
if ($versions.Count -gt 0 -and -not $SaveNewDraft) {
    $versionId = "$(($versions | Select-Object -First 1).versionId)"
    Write-Step "Workflow already has $($versions.Count) version(s); not saving another (idempotent). Validating the newest."
} else {
    $lines = '[{"edgeId":"e-price","name":"Price-mismatch","description":"The invoice price differs from the purchase order price, so a person must approve the difference before it is paid."},{"edgeId":"e-po","name":"Missing-PO","description":"The invoice has no purchase order number, so it cannot be matched and the buyer must be told."},{"edgeId":"e-ready","name":"Ready-to-pay","description":"The invoice matches its purchase order and nothing is wrong, so it can be queued for payment."}]'
    # The whole queue item (invoice, PO number, lines, amount), so the Router decides even when no PDF was extracted.
    $routerTask = "Decide which line this invoice takes. The invoice from the work queue:`n{{input.payload}}"
    $nodes = @(
        $extractNode,
        @{ nodeId = 'router'; nodeType = 'agent.router'; displayName = 'Invoice triage'
           properties = @{ AgentId = "$($triage.agentId)"; AgentVersionId = "$triageVersion"; TaskInput = $routerTask; Lines = $lines; FallbackLine = 'Missing-PO'; TimeoutSeconds = '120' } },
        @{ nodeId = 'approve'; nodeType = 'approval.human'; displayName = 'Approve price difference'
           properties = @{ AssigneeRule = 'role:Approver'; SlaWindowMinutes = '1440' } },
        @{ nodeId = 'email'; nodeType = 'email.send'; displayName = 'Tell the buyer: missing PO'
           properties = @{ ConnectionId = $mailConnectionId; To = $NotifyEmail; Subject = 'Invoice {{input.payload.invoiceNumber}} needs a purchase order'; Body = 'Invoice {{input.payload.invoiceNumber}} from {{input.payload.vendor}} could not be matched to a purchase order. Please check it.'; Format = 'plain' } },
        @{ nodeId = 'queue'; nodeType = 'queue.add_item'; displayName = 'Add to queue: ready to pay'
           properties = @{ QueueId = "$($queue.queueId)"; Mode = 'single'; Content = '{"invoice":"{{input.payload.invoiceNumber}}","vendor":"{{input.payload.vendor}}","amount":"{{input.payload.amount}}"}'; Reference = '{{input.payload.invoiceNumber}}'; OnDuplicate = 'skip' } },
        @{ nodeId = 'end-approved'; nodeType = 'terminal'; displayName = 'Done (approved)'; properties = @{ Outcome = 'Succeeded' } },
        @{ nodeId = 'end-emailed'; nodeType = 'terminal'; displayName = 'Done (buyer told)'; properties = @{ Outcome = 'Succeeded' } },
        @{ nodeId = 'end-queued'; nodeType = 'terminal'; displayName = 'Done (queued)'; properties = @{ Outcome = 'Succeeded' } }
    )
    $edges = @(
        @{ edgeId = 'e-extract'; fromNodeId = 'extract'; toNodeId = 'router'; conditionType = 'Always' },
        @{ edgeId = 'e-price'; fromNodeId = 'router'; toNodeId = 'approve'; conditionType = 'Always' },
        @{ edgeId = 'e-po'; fromNodeId = 'router'; toNodeId = 'email'; conditionType = 'Always' },
        @{ edgeId = 'e-ready'; fromNodeId = 'router'; toNodeId = 'queue'; conditionType = 'Always' },
        @{ edgeId = 'e-approved'; fromNodeId = 'approve'; toNodeId = 'end-approved'; conditionType = 'Always' },
        @{ edgeId = 'e-emailed'; fromNodeId = 'email'; toNodeId = 'end-emailed'; conditionType = 'Always' },
        @{ edgeId = 'e-queued'; fromNodeId = 'queue'; toNodeId = 'end-queued'; conditionType = 'Always' }
    )
    $saved = Invoke-Api -Method POST -Path "/api/v1/workflows/$workflowId/versions/draft" -Body @{ authorId = "$UserId"; startNodeId = 'extract'; nodes = $nodes; edges = $edges }
    $versionId = "$($saved.workflowVersionId)"
    $script:Created.Add("workflow draft version $versionId (the saved Draft; not published)")
    if ($standInNote) { $script:Created.Add($standInNote) }
}

# Step 6b: the workflow's own input queue and a Queue trigger on it, so each invoice item starts one run with input.payload =
# the item content (as the "2. Performer" is started). A separate queue, so the Performer's invoices are never split.
$inputQueue = @($queues | Where-Object { $_.name -eq $InputQueueName }) | Select-Object -First 1
if ($null -eq $inputQueue) {
    $iq = Invoke-Api -Method POST -Path '/api/v1/queues' -Body @{ name = $InputQueueName; maxRetries = 0; projectId = "$ProjectId" }
    $inputQueue = [pscustomobject]@{ name = $InputQueueName; queueId = $iq.queueId }
    $script:Created.Add("input queue '$InputQueueName' ($($inputQueue.queueId))")
} else {
    $script:Reused.Add("input queue '$InputQueueName' ($($inputQueue.queueId))")
}
$triggers = @(Get-Items (Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/triggers"))
$queueTrigger = @($triggers | Where-Object { "$(Get-Prop $_ 'triggerType')" -eq 'Queue' -and "$(Get-Prop $_ 'queueId')" -eq "$($inputQueue.queueId)" }) | Select-Object -First 1
if ($null -eq $queueTrigger) {
    $t = Invoke-Api -Method POST -Path "/api/v1/workflows/$workflowId/triggers" -Body @{ type = 'Queue'; queueId = "$($inputQueue.queueId)"; maxConcurrency = 1 }
    $script:Created.Add("Queue trigger on '$InputQueueName' for '$WorkflowName' ($(Get-Prop $t 'triggerId'))")
} else {
    $script:Reused.Add("Queue trigger on '$InputQueueName' ($(Get-Prop $queueTrigger 'triggerId'))")
}

# Step 6c (optional): copy the newest -FeedInvoices invoices from the source queue into the input queue, one item each.
# The reference gets a time suffix so the same invoice can be fed again on a later try.
if ($FeedInvoices -gt 0) {
    $source = @($queues | Where-Object { $_.name -eq $SourceQueueName }) | Select-Object -First 1
    if ($null -eq $source) { throw "No queue named '$SourceQueueName' in the project to copy invoices from." }
    $page = Invoke-Api -Method GET -Path "/api/v1/queues/$($source.queueId)/items?page=0&pageSize=$([Math]::Min(200, $FeedInvoices * 4))"
    $fed = 0
    $suffix = (Get-Date).ToString('HHmmss')
    foreach ($item in (Get-Items $page)) {
        if ($fed -ge $FeedInvoices) { break }
        # The list answer has no item content; the item's own route does.
        $detail = Invoke-Api -Method GET -Path "/api/v1/queues/$($source.queueId)/items/$($item.itemId)"
        $content = $null
        foreach ($name in @('content', 'specificContent', 'specificContentJson')) { if (-not $content) { $content = Get-Prop $detail $name } }
        if (-not $content) { continue }
        if ($content -isnot [string]) { $content = $content | ConvertTo-Json -Depth 20 -Compress }
        if ($content -notmatch '"invoiceNumber"') { continue }
        $ref = "$(Get-Prop $item 'reference')"
        if (-not $ref) { $ref = "item-$fed" }
        Invoke-Api -Method POST -Path "/api/v1/queues/$($inputQueue.queueId)/items" -Body @{ specificContentJson = $content; reference = "$ref-$suffix"; priority = 0 } | Out-Null
        $fed++
    }
    $script:Created.Add("$fed invoice item(s) copied from '$SourceQueueName' into '$InputQueueName' (each starts one run once the workflow is promoted)")
}

# Step 7: validate through the server's own promotion check (the same gate publish uses, including the Router rules).
Write-Step "Validating version $versionId (GET promotion-check)"
$check = Invoke-Api -Method GET -Path "/api/v1/workflows/$workflowId/versions/$versionId/promotion-check"
Write-Host ($check | ConvertTo-Json -Depth 8)

$script:Manual.Add("PUBLISH workflow '$WorkflowName' (version $versionId): Release > promote, by a second person ($PublisherHint), after the agent version is published and the connection link is approved.")
$script:Manual.Add("APPROVER: the 'Price-mismatch' line pauses for role:Approver. Make sure a person who holds the Approver role is a member of the project (Access).")

Write-Host ''
Write-Host '== Reused ==' -ForegroundColor Green
if ($script:Reused.Count -eq 0) { Write-Host '  (nothing)' } else { $script:Reused | ForEach-Object { Write-Host "  $_" } }
Write-Host '== Created this run ==' -ForegroundColor Green
if ($script:Created.Count -eq 0) { Write-Host '  (nothing: everything already existed)' } else { $script:Created | ForEach-Object { Write-Host "  $_" } }
Write-Host '== Manual steps (the API cannot or must not do these) ==' -ForegroundColor Yellow
$script:Manual | ForEach-Object { Write-Host "  - $_" }
Write-Host "workflowId=$workflowId versionId=$versionId projectId=$ProjectId"
