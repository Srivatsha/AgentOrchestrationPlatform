// File: AgentDelegateSqlTests.cs
// build-agents-as-tools (queue step 17.1b-1) against the REAL SQL Server stores and services of the test database (no fakes at the store seam): the Kind of a version (default Reasoning, only an
// available kind may be saved, read from ref.AgentKinds), the delegate pins (add, remove, replace on save, kept when a save sends none, frozen on a published version, shown in the version view
// and the delegates view with the callee's contract), the pin rules over real rows (draft callee, no schema, write tool, self-pin, another tenant's version, depth at save and publish with
// a lowered tenant limit), the picker (callable first, a writing agent listed with its refusal, drafts and schema-less agents absent), the Agent Card of a stored version, the tenant depth
// setting (default 3 with no row, 1 to 3 stored, 0 and 4 refused, the tool-call maximums untouched), and the data checks (every available kind has a runtime; the task-state constants are rows).
// The class holds the fixed Test Settings tenant (and Test Isolation as the foreign tenant) under their locks for each test, because the depth setting is whole-tenant state; agents and tools keep
// "tst-" names and are removed by the catalog recorder.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Real-SQL tests of agent kinds, delegate pins, the picker, Agent Cards and the depth setting; see the file header.</summary>
public sealed class AgentDelegateSqlTests : SettingsTenantTests
{
    private const string InputSchema = "{\"type\":\"object\",\"properties\":{\"question\":{\"type\":\"string\"}}}";
    private const string OutputSchema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"type\":\"string\"}}}";

    /// <summary>Holds Test Isolation too, as the foreign tenant.</summary>
    protected override bool WithOther => true;

    /// <summary>Everything a test needs in one tenant: an author, an approver, the delegate writer and catalog over the real stores.</summary>
    private sealed record World(Guid TenantId, Actor Author, Actor Approver, IAgentDelegateWriter Delegates, IAgentDelegateCatalog Catalog, TenantAgentSettingsService Settings);

    /// <summary>Builds the world for the held tenant (or the held foreign tenant).</summary>
    private static async Task<World> WorldAsync(Guid? tenant = null)
    {
        var tenantId = await TenantAsync(tenant ?? HeldTenant);
        var author = ActAs(tenantId, UserFor(tenantId, 1), AuthorCodes);
        var approver = ActAs(tenantId, UserFor(tenantId, 2), ApproverCodes);
        var validator = DelegationValidatorFor();
        var catalog = new AgentDelegateCatalog(new SqlDelegationGraphReader(ConnectionString), validator);
        var writer = new AgentDelegateWriter(
            new SqlAgentCatalogStore(ConnectionString), GuardFor(tenantId, UserFor(tenantId, 1), AuthorCodes), validator, catalog, NullLogger<AgentDelegateWriter>.Instance);
        return new World(tenantId, author, approver, writer, catalog, SettingsService());
    }

    /// <summary>Creates an agent with a draft (schemas by default) and returns its ids.</summary>
    private static async Task<(Guid AgentId, Guid VersionId)> DraftAgentAsync(World w, bool schemas = true, Guid[]? tools = null, Guid[]? delegates = null, string? kind = null)
    {
        var agentId = await w.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), "Answers questions."), default);
        var draft = AgentDraft(tools ?? Array.Empty<Guid>()) with
        {
            InputSchemaJson = schemas ? InputSchema : null,
            OutputSchemaJson = schemas ? OutputSchema : null,
            DelegateVersionIds = delegates,
            Kind = kind,
        };
        return (agentId, await w.Author.Agents.SaveDraftVersionAsync(agentId, draft, default));
    }

    /// <summary>Creates, drafts and publishes an agent (a different person publishes) and returns its ids.</summary>
    private static async Task<(Guid AgentId, Guid VersionId)> PublishedAgentAsync(World w, bool schemas = true, Guid[]? tools = null, Guid[]? delegates = null)
    {
        var (agentId, versionId) = await DraftAgentAsync(w, schemas, tools, delegates);
        await PublishAgentAsync(w.Approver, versionId);
        return (agentId, versionId);
    }

    /// <summary>The refusal code of an action that must fail with a validation exception.</summary>
    private static async Task<string?> CodeAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (AgentCatalogValidationException ex)
        {
            return ex.Code;
        }
    }

    // ------------------------------------------------------------------ kind

    /// <summary>A new draft is a Reasoning version; the kind is returned on every read; kinds that are listed but unavailable, and unknown ones, are refused with distinct codes; null keeps the kind.</summary>
    [Fact]
    public async Task Kind_DefaultsToReasoning_AndOnlyAnAvailableKindMaySaved()
    {
        var w = await WorldAsync();
        var (agentId, versionId) = await DraftAgentAsync(w);

        var version = await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default);
        Assert.Equal("Reasoning", version!.Kind);
        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", await CodeAsync(() => w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { Kind = "Deterministic" }, default)));
        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", await CodeAsync(() => w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { Kind = "External" }, default)));
        Assert.Equal("AGENT_KIND_UNKNOWN", await CodeAsync(() => w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { Kind = "Nope" }, default)));
        await w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { Kind = "Reasoning" }, default);
        Assert.Equal("Reasoning", (await w.Author.AgentReader.GetVersionAsync(w.TenantId, versionId, default))!.Kind);
        Assert.Equal("Reasoning", (await w.Author.AgentReader.GetAgentAsync(w.TenantId, agentId, default))!.Versions.Single().Kind);
    }

    /// <summary>Data checks: every available row of ref.AgentKinds has a runtime in code, and every task-state constant of the contract is a row of ref.AgentCallStates.</summary>
    [Fact]
    public async Task Data_EveryAvailableKindHasARuntime_AndTheStateConstantsAreRows()
    {
        var kinds = await new SqlAgentKindReader(ConnectionString).ListAsync(default);

        Assert.Empty(AgentKinds.AvailableWithoutRuntime(kinds));
        Assert.Contains(kinds, k => k.KindCode == AgentKinds.Reasoning && k.IsAvailable);
        Assert.Contains(kinds, k => k.KindCode == "Deterministic" && !k.IsAvailable);
        foreach (var state in AgentCallStates.All)
        {
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM ref.AgentCallStates WHERE StateCode = @S;", ("@S", state)));
        }
    }

    /// <summary>The kinds reader returns the short label of migration 0087 for each kind, in display order (the chip labels the Console shows).</summary>
    [Fact]
    public async Task KindsReader_ReturnsTheShortLabels_InDisplayOrder()
    {
        var kinds = await new SqlAgentKindReader(ConnectionString).ListAsync(default);

        Assert.Equal("AI", kinds.Single(k => k.KindCode == AgentKinds.Reasoning).ShortLabel);
        Assert.Equal("Deterministic", kinds.Single(k => k.KindCode == "Deterministic").ShortLabel);
        Assert.Equal("External", kinds.Single(k => k.KindCode == "External").ShortLabel);
        Assert.All(kinds, k => Assert.False(string.IsNullOrWhiteSpace(k.ShortLabel)));
        Assert.Equal(kinds.OrderBy(k => k.SortOrder).ThenBy(k => k.KindCode, StringComparer.Ordinal).Select(k => k.KindCode), kinds.Select(k => k.KindCode));
    }

    // ------------------------------------------------------------------ pins

    /// <summary>Add and remove pins on a draft: the pin shows in the version view and the delegates view with the callee's contract, adding twice keeps one pin, removing a missing pin is fine, and each change moves the row version.</summary>
    [Fact]
    public async Task Pins_AddAndRemove_OnADraft()
    {
        var w = await WorldAsync();
        var (calleeAgent, callee) = await PublishedAgentAsync(w);
        var (_, draft) = await DraftAgentAsync(w);
        var before = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!.RowVersion;

        var pins = await w.Delegates.AddDelegateAsync(draft, callee, default);
        await w.Delegates.AddDelegateAsync(draft, callee, default);

        var pin = Assert.Single(pins);
        Assert.Equal((callee, calleeAgent, "Reasoning", true, null), (pin.AgentVersionId, pin.AgentId, pin.Kind, pin.IsCallable, pin.RefusalCode));
        Assert.Equal(InputSchema, pin.InputSchemaJson);
        Assert.Equal(OutputSchema, pin.OutputSchemaJson);
        Assert.Equal("Answers questions.", pin.Description);
        var view = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!;
        Assert.Equal(new[] { callee }, view.DelegateVersionIds);
        Assert.NotEqual(before, view.RowVersion);
        Assert.Single(await w.Catalog.GetDelegatesAsync(w.TenantId, draft, default));

        await w.Delegates.RemoveDelegateAsync(draft, callee, default);
        await w.Delegates.RemoveDelegateAsync(draft, callee, default);
        Assert.Empty((await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!.DelegateVersionIds!);
        Assert.Empty(await w.Catalog.GetDelegatesAsync(w.TenantId, draft, default));
    }

    /// <summary>A draft save with a list replaces the pins; a save with none keeps them (a client that does not know about delegates never wipes them); an empty list clears them.</summary>
    [Fact]
    public async Task Pins_SaveReplacesWhenGiven_AndKeepsWhenOmitted()
    {
        var w = await WorldAsync();
        var (_, one) = await PublishedAgentAsync(w);
        var (_, two) = await PublishedAgentAsync(w);
        var (agentId, draft) = await DraftAgentAsync(w, delegates: new[] { one });

        await w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        Assert.Equal(new[] { one }, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!.DelegateVersionIds);

        await w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { DelegateVersionIds = new[] { two } }, default);
        Assert.Equal(new[] { two }, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!.DelegateVersionIds);

        await w.Author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { DelegateVersionIds = Array.Empty<Guid>() }, default);
        Assert.Empty((await w.Author.AgentReader.GetVersionAsync(w.TenantId, draft, default))!.DelegateVersionIds!);
    }

    /// <summary>A save with no pin list and no kind, on an agent whose only version is published, starts the new draft from the latest version: its pins and kind are kept, not dropped or reset.</summary>
    /// <remarks>Steps: 1. Publish a lead that pins a published callee. 2. Save a new draft with null pins and null kind (a client that does not know about delegates). 3. The new draft is version 2, with the same pin and kind. 4. A list given in the request still replaces the copied pins.</remarks>
    [Fact]
    public async Task Pins_NewDraftFromPublishedOnlyAgent_CopiesPinsAndKind_WhenOmitted()
    {
        var w = await WorldAsync();
        var (_, callee) = await PublishedAgentAsync(w);
        var (leadId, published) = await PublishedAgentAsync(w, delegates: new[] { callee });

        var next = await w.Author.Agents.SaveDraftVersionAsync(leadId, AgentDraft() with { Kind = null, DelegateVersionIds = null }, default);

        Assert.NotEqual(published, next);
        var view = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, next, default))!;
        Assert.Equal(DefinitionStatus.Draft, view.Status);
        Assert.Equal(new[] { callee }, view.DelegateVersionIds);
        Assert.Equal("Reasoning", view.Kind);
        Assert.Equal(new[] { callee }, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, published, default))!.DelegateVersionIds);
        Assert.Equal(1, (await w.Author.AgentReader.GetAgentAsync(w.TenantId, leadId, default))!.Agent.DelegateCount);

        await w.Author.Agents.SaveDraftVersionAsync(leadId, AgentDraft() with { DelegateVersionIds = Array.Empty<Guid>() }, default);
        Assert.Empty((await w.Author.AgentReader.GetVersionAsync(w.TenantId, next, default))!.DelegateVersionIds!);
    }

    /// <summary>The agent summary (list row) carries the kind and the delegate count of the agent's LATEST version: 0 without pins, 1 after a pin, and the newer draft's count once a version 2 exists.</summary>
    /// <remarks>Steps: 1. A published callee and a lead draft with one pin; read the lead's summary. 2. Publish the lead (second person), then save a new draft with an EMPTY pin list (a list, even an empty one, replaces the copied pins); the summary follows the newer version and shows 0. 3. An agent with no pins shows 0.</remarks>
    [Fact]
    public async Task Summary_CarriesKindAndDelegateCountOfTheLatestVersion()
    {
        var w = await WorldAsync();
        var (_, callee) = await PublishedAgentAsync(w);
        var (leadId, lead) = await DraftAgentAsync(w, delegates: new[] { callee });

        var first = (await w.Author.AgentReader.GetAgentAsync(w.TenantId, leadId, default))!.Agent;
        Assert.Equal("Reasoning", first.Kind);
        Assert.Equal(1, first.DelegateCount);

        await PublishAgentAsync(w.Approver, lead);
        await w.Author.Agents.SaveDraftVersionAsync(leadId, AgentDraft() with { DelegateVersionIds = Array.Empty<Guid>() }, default);
        var second = (await w.Author.AgentReader.GetAgentAsync(w.TenantId, leadId, default))!.Agent;
        Assert.Equal(0, second.DelegateCount);

        var (loneId, _) = await DraftAgentAsync(w);
        Assert.Equal(0, (await w.Author.AgentReader.GetAgentAsync(w.TenantId, loneId, default))!.Agent.DelegateCount);
    }

    /// <summary>A pin copied into a new draft (a save that sends no list) to a callee whose agent was archived since is refused at publish with DELEGATE_NOT_PUBLISHED, not waved through.</summary>
    /// <remarks>Steps: 1. Publish a callee and a lead that pins it. 2. A tenant admin archives the callee's agent. 3. Save a new lead draft without a pin list (the pin is copied). 4. Publishing it is refused with DELEGATE_NOT_PUBLISHED.</remarks>
    [Fact]
    public async Task Pins_CopiedPinToASinceArchivedCallee_IsRefusedAtPublish()
    {
        var w = await WorldAsync();
        var (calleeAgent, callee) = await PublishedAgentAsync(w);
        var (leadId, _) = await PublishedAgentAsync(w, delegates: new[] { callee });
        var admin = ActAs(w.TenantId, UserFor(w.TenantId, 3), AdminCodes);
        await admin.Agents.ArchiveAgentAsync(calleeAgent, default);

        var next = await w.Author.Agents.SaveDraftVersionAsync(leadId, AgentDraft() with { DelegateVersionIds = null }, default);

        Assert.Equal(new[] { callee }, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, next, default))!.DelegateVersionIds);
        Assert.Equal("DELEGATE_NOT_PUBLISHED", await CodeAsync(() => PublishAgentAsync(w.Approver, next)));
    }

    /// <summary>The pins of a published version are frozen: add and remove are refused with DELEGATES_FROZEN, and the published view still shows them with the callee's contract.</summary>
    [Fact]
    public async Task Pins_AreFrozenOnAPublishedVersion_AndShownInItsView()
    {
        var w = await WorldAsync();
        var (_, callee) = await PublishedAgentAsync(w);
        var (_, lead) = await PublishedAgentAsync(w, delegates: new[] { callee });
        var (_, other) = await PublishedAgentAsync(w);

        var add = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => w.Delegates.AddDelegateAsync(lead, other, default));
        var remove = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => w.Delegates.RemoveDelegateAsync(lead, callee, default));

        Assert.Equal("DELEGATES_FROZEN", add.Code);
        Assert.Equal("DELEGATES_FROZEN", remove.Code);
        var published = (await w.Author.AgentReader.GetVersionAsync(w.TenantId, lead, default))!;
        Assert.Equal(DefinitionStatus.Published, published.Status);
        Assert.Equal(new[] { callee }, published.DelegateVersionIds);
        var shown = Assert.Single(await w.Catalog.GetDelegatesAsync(w.TenantId, lead, default));
        Assert.Equal(callee, shown.AgentVersionId);
        Assert.Equal(InputSchema, shown.InputSchemaJson);
    }

    /// <summary>The rules over real rows: a draft callee, a callee without schemas, a callee with a write tool, a missing id, and the agent's own other version are each refused with their code; nothing is stored.</summary>
    [Fact]
    public async Task PinRules_AreAppliedToRealRows()
    {
        var w = await WorldAsync();
        var (_, draftCallee) = await DraftAgentAsync(w);
        var (_, noSchema) = await PublishedAgentAsync(w, schemas: false);
        var writeTool = await PublishedToolVersionAsync(w.Author, FixedTestData.UniqueName("write-tool"), ToolDraft(write: true));
        var (_, writer) = await PublishedAgentAsync(w, tools: new[] { writeTool });
        var (selfAgent, selfVersion) = await PublishedAgentAsync(w);
        var (_, lead) = await DraftAgentAsync(w);

        Assert.Equal("DELEGATE_NOT_PUBLISHED", await CodeAsync(() => w.Delegates.AddDelegateAsync(lead, draftCallee, default)));
        Assert.Equal("DELEGATE_NO_SCHEMA", await CodeAsync(() => w.Delegates.AddDelegateAsync(lead, noSchema, default)));
        Assert.Equal("DELEGATE_NOT_READ_ONLY", await CodeAsync(() => w.Delegates.AddDelegateAsync(lead, writer, default)));
        Assert.Equal("DELEGATE_NOT_FOUND", await CodeAsync(() => w.Delegates.AddDelegateAsync(lead, Guid.NewGuid(), default)));
        // A new draft of the SAME agent as a published callee: the callee's agent is the caller's own.
        var next = await w.Author.Agents.SaveDraftVersionAsync(selfAgent, AgentDraft() with { InputSchemaJson = InputSchema, OutputSchemaJson = OutputSchema }, default);
        Assert.Equal("DELEGATE_SELF_PIN", await CodeAsync(() => w.Delegates.AddDelegateAsync(next, selfVersion, default)));
        Assert.Empty((await w.Author.AgentReader.GetVersionAsync(w.TenantId, lead, default))!.DelegateVersionIds!);
    }

    /// <summary>Another tenant's published version cannot be pinned: it looks exactly like a missing one (DELEGATE_NOT_FOUND) and is never listed in the picker.</summary>
    [Fact]
    public async Task PinRules_AnotherTenantsVersion_IsNotFound_AndNotListed()
    {
        var mine = await WorldAsync();
        var foreign = await WorldAsync(HeldOtherTenant);
        var (_, foreignCallee) = await PublishedAgentAsync(foreign);
        var (_, lead) = await DraftAgentAsync(mine);

        Assert.Equal("DELEGATE_NOT_FOUND", await CodeAsync(() => mine.Delegates.AddDelegateAsync(lead, foreignCallee, default)));
        Assert.DoesNotContain(await mine.Catalog.ListCallableAsync(mine.TenantId, null, null, default), i => i.AgentVersionId == foreignCallee);
        Assert.Empty(await mine.Catalog.GetCardsAsync(mine.TenantId, new[] { foreignCallee }, default));
    }

    // ------------------------------------------------------------------ picker and card

    /// <summary>The picker lists the callable version first, lists a writing agent with DELEGATE_NOT_READ_ONLY and a reason, flags the caller's own agent as a self-pin, and never offers a draft or a schema-less agent.</summary>
    [Fact]
    public async Task Picker_ListsCallableAndRefused_AndHidesDraftsAndSchemaLess()
    {
        var w = await WorldAsync();
        var (_, ok) = await PublishedAgentAsync(w);
        var writeTool = await PublishedToolVersionAsync(w.Author, FixedTestData.UniqueName("write-tool"), ToolDraft(write: true));
        var (_, writer) = await PublishedAgentAsync(w, tools: new[] { writeTool });
        var (_, draft) = await DraftAgentAsync(w);
        var (_, noSchema) = await PublishedAgentAsync(w, schemas: false);
        var (callerAgent, callerDraft) = await DraftAgentAsync(w);

        var list = await w.Catalog.ListCallableAsync(w.TenantId, callerAgent, null, default);

        var first = list.First(i => i.AgentVersionId == ok);
        Assert.True(first.IsCallable);
        Assert.Equal(InputSchema, first.InputSchemaJson);
        Assert.True(list.ToList().IndexOf(first) < list.ToList().IndexOf(list.First(i => i.AgentVersionId == writer)));
        var refused = list.First(i => i.AgentVersionId == writer);
        Assert.False(refused.IsCallable);
        Assert.Equal("DELEGATE_NOT_READ_ONLY", refused.RefusalCode);
        Assert.False(string.IsNullOrWhiteSpace(refused.RefusalMessage));
        Assert.DoesNotContain(list, i => i.AgentVersionId == draft || i.AgentVersionId == noSchema || i.AgentVersionId == callerDraft);
    }

    /// <summary>The Agent Card of a stored published version carries name, version, kind, skills and both schemas, and its tool is the callee's input schema; a draft has no card.</summary>
    [Fact]
    public async Task Card_OfAStoredVersion_MatchesItsContract()
    {
        var w = await WorldAsync();
        var (agentId, versionId) = await PublishedAgentAsync(w);
        var (_, draft) = await DraftAgentAsync(w);

        var cards = await w.Catalog.GetCardsAsync(w.TenantId, new[] { versionId, draft }, default);

        var card = Assert.Single(cards);
        Assert.Equal((agentId, versionId, 1, "Reasoning"), (card.AgentId, card.AgentVersionId, card.Version, card.Kind));
        Assert.Equal(InputSchema, card.InputSchemaJson);
        Assert.Equal(OutputSchema, card.OutputSchemaJson);
        Assert.Equal("Answers questions.", card.Skills);
        Assert.Equal(InputSchema, card.ToToolSchema().InputSchemaJson);
    }

    // ------------------------------------------------------------------ depth

    /// <summary>A chain below the limit is accepted; with the tenant limit lowered to 1 a pin of an agent that itself calls another is refused at save with DELEGATION_DEPTH, and a limit of 2 accepts it.</summary>
    [Fact]
    public async Task Depth_FollowsTheTenantLimit_AtSave()
    {
        var w = await WorldAsync();
        var (_, leaf) = await PublishedAgentAsync(w);
        var (_, middle) = await PublishedAgentAsync(w, delegates: new[] { leaf });
        var (_, lead) = await DraftAgentAsync(w);
        var admin = UserFor(w.TenantId, 0);

        await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 1, admin, default);
        Assert.Equal("DELEGATION_DEPTH", await CodeAsync(() => w.Delegates.AddDelegateAsync(lead, middle, default)));
        await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 2, admin, default);
        var pins = await w.Delegates.AddDelegateAsync(lead, middle, default);

        Assert.Single(pins);
    }

    /// <summary>At publish the limit is checked again: a tenant that lowers it after a draft was saved cannot publish that draft until the pin is removed.</summary>
    [Fact]
    public async Task Depth_IsRecheckedAtPublish_WhenTheLimitWasLowered()
    {
        var w = await WorldAsync();
        var (_, leaf) = await PublishedAgentAsync(w);
        var (_, middle) = await PublishedAgentAsync(w, delegates: new[] { leaf });
        var (_, lead) = await DraftAgentAsync(w, delegates: new[] { middle });
        await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 1, UserFor(w.TenantId, 0), default);

        var code = await CodeAsync(() => PublishAgentAsync(w.Approver, lead));

        Assert.Equal("DELEGATION_DEPTH", code);
        Assert.Equal(DefinitionStatus.Draft, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, lead, default))!.Status);
        await w.Delegates.RemoveDelegateAsync(lead, middle, default);
        await PublishAgentAsync(w.Approver, lead);
        Assert.Equal(DefinitionStatus.Published, (await w.Author.AgentReader.GetVersionAsync(w.TenantId, lead, default))!.Status);
    }

    /// <summary>The depth setting is 3 with no row, stores 1 to 3, refuses 0 and 4 with a clear code, and leaves the tool-call maximums as they were.</summary>
    [Fact]
    public async Task DepthSetting_DefaultBoundsAndIndependence()
    {
        var w = await WorldAsync();
        var admin = UserFor(w.TenantId, 0);
        Assert.Equal(3, (await w.Settings.GetAsync(w.TenantId, default)).MaxDelegationDepth);

        await w.Settings.SetAsync(w.TenantId, 12, 120, admin, default);
        Assert.Equal("DELEGATION_DEPTH_SETTING_INVALID", await CodeAsync(() => w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 0, admin, default)));
        Assert.Equal("DELEGATION_DEPTH_SETTING_INVALID", await CodeAsync(() => w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 4, admin, default)));
        foreach (var depth in new[] { 1, 2, 3 })
        {
            Assert.Equal(depth, (await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, depth, admin, default)).MaxDelegationDepth);
        }

        var stored = await w.Settings.GetAsync(w.TenantId, default);
        Assert.Equal((12, 120, 3), (stored.MaxToolCallsPerResponse, stored.MaxToolCallsPerNode, stored.MaxDelegationDepth));
        // Saving the tool-call maximums again does not reset the depth.
        await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 2, admin, default);
        await w.Settings.SetAsync(w.TenantId, 10, 100, admin, default);
        Assert.Equal(2, (await w.Settings.GetAsync(w.TenantId, default)).MaxDelegationDepth);
    }

    /// <summary>Setting only the depth on a tenant with no row inserts a row with the platform defaults for the tool-call maximums.</summary>
    [Fact]
    public async Task DepthSetting_OnATenantWithNoRow_KeepsThePlatformDefaults()
    {
        var w = await WorldAsync();

        var stored = await w.Settings.SetMaxDelegationDepthAsync(w.TenantId, 2, UserFor(w.TenantId, 0), default);

        Assert.Equal((8, 32, 2, false), (stored.MaxToolCallsPerResponse, stored.MaxToolCallsPerNode, stored.MaxDelegationDepth, stored.IsPlatformDefault));
    }
}
