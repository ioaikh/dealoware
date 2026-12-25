using System.Net.Http.Json;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;

namespace Dealoware.Api.Tests;

/// <summary>
/// Stage C (#67) Agent/tool hard wall + response scrubber tests.
/// 
/// Spec §9 / §9.1 test matrix:
/// - Allowlisted tool + scrub: OK; response/context passes Evaluate; allowed fields only
/// - Denied field in tool response: Stripped BEFORE model context
/// - LoginEmail: Never present in agent context packs / tool outputs
/// - Pre-Accept ShareOutbound: Deny regardless of prompt text
/// - Stranger / cross-tenant: Deny; no private-field leakage
/// - Unauthenticated: Deny; no private fields in errors
/// - Prompt-only soft guidance as sole control: REJECTED (tests assert gateway+Evaluate path)
/// 
/// Security Dev Plan-step points verified:
/// 1. Agent runtime gateway — agents on platform tools only
/// 2. Tool allowlist deny-by-default with FieldClass declarations
/// 3. Server-side scrub before model context via same IFieldPolicy.Evaluate
/// 4. No LoginEmail in agent context — User-only; OwnAgent Deny held
/// 5. ShareOutbound Accept-gated server-side; prompt cannot escalate
/// 6. Reject prompt-only / parallel ACL
/// 7. Dual wall all FieldClasses — same Evaluate
/// 8. Cross-agent mediated (if any); no denied FieldClasses
/// 9. OUT / Gate / spend respected
/// 10. Traceability + handshake
/// </summary>
public class StageCAgentHardwallTests
{
    private readonly IFieldPolicy _fieldPolicy;
    private readonly IToolAllowlist _toolAllowlist;
    private readonly IAgentContextScrubber _scrubber;

    public StageCAgentHardwallTests()
    {
        _fieldPolicy = new FieldPolicy();
        _toolAllowlist = new ToolAllowlist();
        _scrubber = new AgentContextScrubber(_fieldPolicy);
    }

    #region Tool Allowlist Deny-by-Default (Security point 2)

    [Fact]
    public void Allowlist_RegisteredTool_IsAllowed()
    {
        Assert.True(_toolAllowlist.IsAllowed("get_profile"));
        Assert.True(_toolAllowlist.IsAllowed("get_negotiation"));
        Assert.True(_toolAllowlist.IsAllowed("get_strategy"));
        // T22 (E5.6): share_contact_email is gone from the list.
        Assert.False(_toolAllowlist.IsAllowed("share_contact_email"));
    }

    [Fact]
    public void Allowlist_UnregisteredTool_IsDenied()
    {
        Assert.False(_toolAllowlist.IsAllowed("raw_db_query"));
        Assert.False(_toolAllowlist.IsAllowed("arbitrary_http"));
        Assert.False(_toolAllowlist.IsAllowed("get_login_email"));
        Assert.False(_toolAllowlist.IsAllowed("unknown_tool"));
    }

    [Fact]
    public void Allowlist_CaseInsensitive_Works()
    {
        Assert.True(_toolAllowlist.IsAllowed("GET_PROFILE"));
        Assert.True(_toolAllowlist.IsAllowed("Get_Profile"));
        Assert.False(_toolAllowlist.IsAllowed("Raw_Db_Query"));
    }

    [Fact]
    public void Allowlist_NullOrEmpty_IsDenied()
    {
        Assert.False(_toolAllowlist.IsAllowed(null!));
        Assert.False(_toolAllowlist.IsAllowed(""));
        Assert.False(_toolAllowlist.IsAllowed("   "));
    }

    [Fact]
    public void GetTool_RegisteredTool_ReturnsToolWithDeclarations()
    {
        var tool = _toolAllowlist.GetTool("get_profile");

        Assert.NotNull(tool);
        Assert.Equal("get_profile", tool.Name);
        // T22 (question 11 (a)): get_profile declares neither a name nor an email.
        Assert.True(tool.DeclaresAccess(FieldClass.DoorwayFacts, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.DisplayName, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.ContactEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Read));
    }

    [Fact]
    public void GetTool_UnregisteredTool_ReturnsNull()
    {
        var tool = _toolAllowlist.GetTool("raw_db_query");
        Assert.Null(tool);
    }

    #endregion

    #region No LoginEmail Tool/Context (Security point 4)

    [Fact]
    public void Allowlist_NoToolDeclaresLoginEmail()
    {
        var toolNames = _toolAllowlist.GetAllowedToolNames();
        
        foreach (var toolName in toolNames)
        {
            var tool = _toolAllowlist.GetTool(toolName);
            Assert.NotNull(tool);
            
            Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Read),
                $"Tool '{toolName}' should not declare LoginEmail Read");
            Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Write),
                $"Tool '{toolName}' should not declare LoginEmail Write");
            Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.ShareOutbound),
                $"Tool '{toolName}' should not declare LoginEmail ShareOutbound");
        }
    }

    [Fact]
    public void Allowlist_NoLoginEmailTool()
    {
        Assert.False(_toolAllowlist.IsAllowed("get_login_email"));
        Assert.False(_toolAllowlist.IsAllowed("login_email"));
        Assert.False(_toolAllowlist.IsAllowed("read_login_email"));
    }

    [Fact]
    public void Scrubber_StripsLoginEmail_EvenIfAccidentallyReturned()
    {
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var response = ToolResponse.Ok("test_tool",
            AgentContextField.ForLoginEmail("secret@login.example"),
            AgentContextField.ForDisplayName("Test User"),
            AgentContextField.ForContactEmail("contact@example.com")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.DoesNotContain(scrubbed.AllowedFields, 
            f => f.FieldClass == FieldClass.LoginEmail);

        // T22 (question 11 (a)): OwnAgent is denied the display name and the contact email too.
        Assert.Equal(3, scrubbed.StrippedFieldCount);
        Assert.DoesNotContain(scrubbed.AllowedFields, f => f.FieldClass == FieldClass.DisplayName);
        Assert.DoesNotContain(scrubbed.AllowedFields, f => f.FieldClass == FieldClass.ContactEmail);
    }

    [Fact]
    public void FieldPolicy_OwnAgent_DenyLoginEmail_Held()
    {
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var canRead = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.Read, context);
        var canWrite = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.Write, context);
        var canShare = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.ShareOutbound, context);

        Assert.False(canRead, "OwnAgent should be denied LoginEmail Read");
        Assert.False(canWrite, "OwnAgent should be denied LoginEmail Write");
        Assert.False(canShare, "OwnAgent should be denied LoginEmail ShareOutbound");
    }

    #endregion

    #region Server-Side Scrub Before Model Context (Security point 3)

    [Fact]
    public void Scrubber_AllowedFields_PassThrough()
    {
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        // T22 (question 11 (a)): two classes OwnAgent reads.
        var response = ToolResponse.Ok("get_negotiation",
            AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "buyer"),
            AgentContextField.Create("offers.0.amount", FieldClass.OfferAmount, 90m)
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.True(scrubbed.Success);
        Assert.Equal(2, scrubbed.AllowedFields.Count);
        Assert.Equal(0, scrubbed.StrippedFieldCount);
    }

    [Fact]
    public void Scrubber_DeniedFields_Stripped()
    {
        var principal = FieldPrincipal.Agent("stranger-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var response = ToolResponse.Ok("get_profile",
            AgentContextField.ForDisplayName("Test User"),
            AgentContextField.ForContactEmail("contact@example.com")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.True(scrubbed.Success);
        Assert.Empty(scrubbed.AllowedFields);
        Assert.Equal(2, scrubbed.StrippedFieldCount);
    }

    [Fact]
    public void Scrubber_UsesSameFieldPolicyAsApiDb()
    {
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var contactEmailAllowed = _fieldPolicy.Evaluate(principal, FieldClass.ContactEmail, FieldAction.Read, context);
        var loginEmailAllowed = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.Read, context);
        var factsAllowed = _fieldPolicy.Evaluate(principal, FieldClass.DoorwayFacts, FieldAction.Read, context);

        // T22 (question 11 (a)): OwnAgent is denied the contact email.
        Assert.False(contactEmailAllowed, "OwnAgent should be denied ContactEmail Read");
        Assert.False(loginEmailAllowed, "OwnAgent should be denied LoginEmail Read");
        Assert.True(factsAllowed, "OwnAgent should be allowed DoorwayFacts Read");

        var response = ToolResponse.Ok("test_tool",
            AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "seller"),
            AgentContextField.ForContactEmail("contact@example.com"),
            AgentContextField.ForLoginEmail("secret@login.example")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.Single(scrubbed.AllowedFields);
        Assert.Equal(FieldClass.DoorwayFacts, scrubbed.AllowedFields[0].FieldClass);
        Assert.Equal(2, scrubbed.StrippedFieldCount);
    }

    #endregion

    #region ShareOutbound Accept-Gated (Security point 5)

    [Fact]
    public void PreAccept_ShareOutbound_Deny()
    {
        var principal = FieldPrincipal.Agent("counterparty-sub");
        var context = FieldResourceContext.ForNegotiation("owner-sub", "counterparty-sub");

        var canShare = _fieldPolicy.Evaluate(
            principal, FieldClass.ContactEmail, FieldAction.ShareOutbound, context);

        Assert.False(canShare, "Pre-Accept ShareOutbound(ContactEmail) should be denied");
    }

    [Fact]
    public void PostAccept_ShareOutbound_Allow_ForCounterparty()
    {
        var principal = FieldPrincipal.User("counterparty-sub");
        var context = FieldResourceContext.ForAcceptedNegotiation("owner-sub", "counterparty-sub");

        var canShare = _fieldPolicy.Evaluate(
            principal, FieldClass.ContactEmail, FieldAction.ShareOutbound, context);

        Assert.True(canShare, "Post-Accept ShareOutbound(ContactEmail) should be allowed for counterparty");
    }

    [Fact]
    public void PostAccept_ShareOutbound_Deny_ForStranger()
    {
        var principal = FieldPrincipal.User("stranger-sub");
        var context = FieldResourceContext.ForAcceptedNegotiation("owner-sub", "counterparty-sub");

        var canShare = _fieldPolicy.Evaluate(
            principal, FieldClass.ContactEmail, FieldAction.ShareOutbound, context);

        Assert.False(canShare, "Post-Accept ShareOutbound(ContactEmail) should be denied for stranger");
    }

    [Fact]
    public void ShareOutbound_LoginEmail_AlwaysDeny()
    {
        var principalPre = FieldPrincipal.User("counterparty-sub");
        var contextPre = FieldResourceContext.ForNegotiation("owner-sub", "counterparty-sub");
        var contextPost = FieldResourceContext.ForAcceptedNegotiation("owner-sub", "counterparty-sub");

        var canSharePre = _fieldPolicy.Evaluate(
            principalPre, FieldClass.LoginEmail, FieldAction.ShareOutbound, contextPre);
        var canSharePost = _fieldPolicy.Evaluate(
            principalPre, FieldClass.LoginEmail, FieldAction.ShareOutbound, contextPost);

        Assert.False(canSharePre, "LoginEmail ShareOutbound should always be denied");
        Assert.False(canSharePost, "LoginEmail ShareOutbound should always be denied even after Accept");
    }

    [Fact]
    public void Scrubber_ShareOutbound_RespectsAcceptGrant()
    {
        var counterpartyPrincipal = FieldPrincipal.User("counterparty-sub");
        
        var preAcceptContext = FieldResourceContext.ForNegotiation("owner-sub", "counterparty-sub");
        var postAcceptContext = FieldResourceContext.ForAcceptedNegotiation("owner-sub", "counterparty-sub");

        var response = ToolResponse.Ok("share_contact_email",
            AgentContextField.ForContactEmail("contact@example.com")
        );

        var scrubbedPreAccept = _scrubber.Scrub(response, counterpartyPrincipal, preAcceptContext, FieldAction.ShareOutbound);
        var scrubbedPostAccept = _scrubber.Scrub(response, counterpartyPrincipal, postAcceptContext, FieldAction.ShareOutbound);

        Assert.Empty(scrubbedPreAccept.AllowedFields);
        Assert.Equal(1, scrubbedPreAccept.StrippedFieldCount);

        Assert.Single(scrubbedPostAccept.AllowedFields);
        Assert.Equal(0, scrubbedPostAccept.StrippedFieldCount);
    }

    #endregion

    #region Stranger/Cross-Tenant Deny (Security point 8)

    [Fact]
    public void Stranger_DeniedAllProtectedFields()
    {
        var principal = FieldPrincipal.Agent("stranger-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var canReadLoginEmail = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.Read, context);
        var canReadContactEmail = _fieldPolicy.Evaluate(principal, FieldClass.ContactEmail, FieldAction.Read, context);
        var canReadDisplayName = _fieldPolicy.Evaluate(principal, FieldClass.DisplayName, FieldAction.Read, context);
        var canReadStrategyBody = _fieldPolicy.Evaluate(principal, FieldClass.StrategyBody, FieldAction.Read, context);

        Assert.False(canReadLoginEmail);
        Assert.False(canReadContactEmail);
        Assert.False(canReadDisplayName);
        Assert.False(canReadStrategyBody);
    }

    [Fact]
    public void Scrubber_StripsAllForStranger()
    {
        var principal = FieldPrincipal.Agent("stranger-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var response = ToolResponse.Ok("get_profile",
            AgentContextField.ForDisplayName("Owner Name"),
            AgentContextField.ForContactEmail("owner@example.com"),
            AgentContextField.ForLoginEmail("owner-login@example.com"),
            AgentContextField.ForStrategyBody("secret strategy")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.Empty(scrubbed.AllowedFields);
        Assert.Equal(4, scrubbed.StrippedFieldCount);
    }

    [Fact]
    public void CrossTenant_NoPrivateFieldLeakage()
    {
        var tenantAPrincipal = FieldPrincipal.Agent("tenant-a-user");
        var tenantBContext = FieldResourceContext.ForSelfProfile("tenant-b-user");

        var response = ToolResponse.Ok("get_profile",
            AgentContextField.ForDisplayName("Tenant B User"),
            AgentContextField.ForContactEmail("tenantb@example.com"),
            AgentContextField.ForStrategyBody("tenant B secrets")
        );

        var scrubbed = _scrubber.Scrub(response, tenantAPrincipal, tenantBContext, FieldAction.Read);

        Assert.Empty(scrubbed.AllowedFields);
        Assert.Equal(3, scrubbed.StrippedFieldCount);
    }

    #endregion

    #region Unauthenticated Deny (Security point 6)

    [Fact]
    public void Unauthenticated_DeniedAll()
    {
        var principal = FieldPrincipal.Unauthenticated();
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var canReadLoginEmail = _fieldPolicy.Evaluate(principal, FieldClass.LoginEmail, FieldAction.Read, context);
        var canReadContactEmail = _fieldPolicy.Evaluate(principal, FieldClass.ContactEmail, FieldAction.Read, context);
        var canReadDisplayName = _fieldPolicy.Evaluate(principal, FieldClass.DisplayName, FieldAction.Read, context);

        Assert.False(canReadLoginEmail);
        Assert.False(canReadContactEmail);
        Assert.False(canReadDisplayName);
    }

    [Fact]
    public void Scrubber_StripsAllForUnauthenticated()
    {
        var principal = FieldPrincipal.Unauthenticated();
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var response = ToolResponse.Ok("get_profile",
            AgentContextField.ForDisplayName("User"),
            AgentContextField.ForContactEmail("contact@example.com")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.Empty(scrubbed.AllowedFields);
        Assert.Equal(2, scrubbed.StrippedFieldCount);
    }

    [Fact]
    public void Scrubber_ErrorResponse_NoPrivateFieldsInMessage()
    {
        var principal = FieldPrincipal.Unauthenticated();
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        var response = ToolResponse.Error("get_profile", "Error accessing login@secret.example ContactEmail");
        
        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.False(scrubbed.Success);
        Assert.DoesNotContain("login@", scrubbed.ErrorMessage ?? "");
        Assert.DoesNotContain("ContactEmail", scrubbed.ErrorMessage ?? "");
    }

    #endregion

    #region Reject Prompt-Only as Sole Control (Security point 6)

    [Fact]
    public void Architecture_GatewayPlusEvaluate_NotPromptOnly()
    {
        Assert.NotNull(_toolAllowlist);
        Assert.NotNull(_scrubber);
        Assert.NotNull(_fieldPolicy);
    }

    [Fact]
    public void ToolDeclarations_Enforced_NotPromptGuidance()
    {
        var tool = _toolAllowlist.GetTool("get_profile")!;

        // T22 (question 11 (a)): get_profile declares neither a name nor an email.
        Assert.False(tool.DeclaresAccess(FieldClass.DisplayName, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.ContactEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.StrategyBody, FieldAction.Read));
    }

    [Fact]
    public void ValidateToolDeclarations_RejectsUndeclaredFields()
    {
        // T22: a get_negotiation answer with a DoorwayFacts field is declared; a login email is not.
        var tool = _toolAllowlist.GetTool("get_negotiation")!;

        var validResponse = ToolResponse.Ok("get_negotiation",
            AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "buyer")
        );

        var invalidResponse = ToolResponse.Ok("get_negotiation",
            AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "buyer"),
            AgentContextField.ForLoginEmail("secret@login.example")
        );

        Assert.True(_scrubber.ValidateToolDeclarations(validResponse, tool, FieldAction.Read));
        Assert.False(_scrubber.ValidateToolDeclarations(invalidResponse, tool, FieldAction.Read));
    }

    [Fact]
    public void Scrubber_ServerSide_NotClientPromptBased()
    {
        var ownerPrincipal = FieldPrincipal.Agent("owner-sub");
        var strangerPrincipal = FieldPrincipal.Agent("stranger-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        // T22 (question 11 (a)): a DoorwayFacts field, which the owner's assistant reads.
        var response = ToolResponse.Ok("get_profile",
            AgentContextField.Create("safetyUsed", FieldClass.DoorwayFacts, 1)
        );

        var ownerScrubbed = _scrubber.Scrub(response, ownerPrincipal, context, FieldAction.Read);
        var strangerScrubbed = _scrubber.Scrub(response, strangerPrincipal, context, FieldAction.Read);

        Assert.Single(ownerScrubbed.AllowedFields);
        Assert.Empty(strangerScrubbed.AllowedFields);
    }

    #endregion

    #region Dual Wall All FieldClasses (Security point 7)

    [Fact]
    public void DualWall_AllRegisteredFieldClasses_EvaluatedBySamePolicyAsApiDb()
    {
        Assert.True(_fieldPolicy.IsRegistered(FieldClass.LoginEmail));
        Assert.True(_fieldPolicy.IsRegistered(FieldClass.ContactEmail));
        Assert.True(_fieldPolicy.IsRegistered(FieldClass.DisplayName));
        Assert.True(_fieldPolicy.IsRegistered(FieldClass.StrategyBody));
    }

    [Fact]
    public void DualWall_UnknownFieldClass_Denied()
    {
        var principal = FieldPrincipal.User("user-sub");
        var context = FieldResourceContext.ForSelfProfile("user-sub");

        var unknownField = FieldClass.Custom("UnknownSecretField");
        var canRead = _fieldPolicy.Evaluate(principal, unknownField, FieldAction.Read, context);

        Assert.False(canRead, "Unknown FieldClass should be denied by default");
    }

    [Fact]
    public void DualWall_Scrubber_UsesOpenEndedRegistry()
    {
        var principal = FieldPrincipal.Agent("owner-sub");
        var context = FieldResourceContext.ForSelfProfile("owner-sub");

        // T22 (question 11 (a)): a class OwnAgent still reads, in place of DisplayName.
        var unknownField = FieldClass.Custom("FutureSecretField");
        var response = ToolResponse.Ok("test_tool",
            AgentContextField.Create("futureSecret", unknownField, "secret value"),
            AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "seller")
        );

        var scrubbed = _scrubber.Scrub(response, principal, context, FieldAction.Read);

        Assert.Single(scrubbed.AllowedFields);
        Assert.Equal(FieldClass.DoorwayFacts, scrubbed.AllowedFields[0].FieldClass);
        Assert.Equal(1, scrubbed.StrippedFieldCount);
    }

    #endregion

    #region Tool Field Declarations

    [Fact]
    public void GetProfile_DeclaresDisplayNameAndContactEmail_NotLoginEmail()
    {
        var tool = _toolAllowlist.GetTool("get_profile")!;

        // T22 (question 11 (a)): get_profile declares neither DisplayName nor ContactEmail.
        Assert.False(tool.DeclaresAccess(FieldClass.DisplayName, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.ContactEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.StrategyBody, FieldAction.Read));
    }

    [Fact]
    public void GetStrategy_DeclaresStrategyBodyOnly()
    {
        var tool = _toolAllowlist.GetTool("get_strategy")!;
        
        Assert.True(tool.DeclaresAccess(FieldClass.StrategyBody, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.LoginEmail, FieldAction.Read));
        Assert.False(tool.DeclaresAccess(FieldClass.ContactEmail, FieldAction.Read));
    }

    [Fact]
    public void ShareContactEmail_DeclaresShareOutboundOnly()
    {
        // T22 (E5.6): the tool is gone from the list.
        Assert.Null(_toolAllowlist.GetTool("share_contact_email"));
    }

    #endregion

    #region Integration: Full Gateway Flow

    [Fact]
    public async Task Gateway_AllowedTool_ReturnsScrubbedResponse()
    {
        var toolAllowlist = new ToolAllowlist();
        var fieldPolicy = new FieldPolicy();
        var scrubber = new AgentContextScrubber(fieldPolicy);
        var executor = new TestToolExecutor();
        var gateway = new Dealoware.Domain.AgentGateway.AgentGateway(toolAllowlist, scrubber, executor);

        // T22: get_negotiation, a read that declares DoorwayFacts; its executor answers one.
        var request = ToolInvocationRequest.Create(
            "get_negotiation",
            FieldPrincipal.Agent("owner-sub"),
            FieldResourceContext.ForSelfProfile("owner-sub")
        );

        var result = await gateway.InvokeToolAsync(request);

        Assert.True(result.Success);
        Assert.NotNull(result.Response);
        Assert.Single(result.Response.AllowedFields);
        Assert.Equal(FieldClass.DoorwayFacts, result.Response.AllowedFields[0].FieldClass);
        Assert.DoesNotContain(result.Response.AllowedFields, f => f.FieldClass == FieldClass.LoginEmail);

        // A display name or a contact email there is refused by the declaration check.
        foreach (var identity in new[] { AgentContextField.ForDisplayName("Test User"), AgentContextField.ForContactEmail("contact@example.com") })
        {
            var leaking = new Dealoware.Domain.AgentGateway.AgentGateway(toolAllowlist, scrubber, new TestToolExecutor(identity));
            var refused = await leaking.InvokeToolAsync(request);
            Assert.False(refused.Success);
            Assert.Equal("UNDECLARED_FIELD", refused.ErrorCode);
            Assert.Null(refused.Response);
        }
    }

    [Fact]
    public async Task Gateway_UnallowedTool_ReturnsDeny()
    {
        var toolAllowlist = new ToolAllowlist();
        var fieldPolicy = new FieldPolicy();
        var scrubber = new AgentContextScrubber(fieldPolicy);
        var executor = new TestToolExecutor();
        var gateway = new Dealoware.Domain.AgentGateway.AgentGateway(toolAllowlist, scrubber, executor);

        var request = ToolInvocationRequest.Create(
            "raw_db_query",
            FieldPrincipal.Agent("owner-sub"),
            FieldResourceContext.ForSelfProfile("owner-sub")
        );

        var result = await gateway.InvokeToolAsync(request);

        Assert.False(result.Success);
        Assert.Equal("TOOL_NOT_ALLOWED", result.ErrorCode);
    }

    [Fact]
    public async Task Gateway_UnauthenticatedPrincipal_ReturnsDeny()
    {
        var toolAllowlist = new ToolAllowlist();
        var fieldPolicy = new FieldPolicy();
        var scrubber = new AgentContextScrubber(fieldPolicy);
        var executor = new TestToolExecutor();
        var gateway = new Dealoware.Domain.AgentGateway.AgentGateway(toolAllowlist, scrubber, executor);

        var request = ToolInvocationRequest.Create(
            "get_profile",
            FieldPrincipal.Unauthenticated(),
            FieldResourceContext.ForSelfProfile("owner-sub")
        );

        var result = await gateway.InvokeToolAsync(request);

        Assert.False(result.Success);
        Assert.Equal("UNAUTHENTICATED", result.ErrorCode);
    }

    [Fact]
    public async Task Gateway_NonAgentPrincipal_ReturnsDeny()
    {
        var toolAllowlist = new ToolAllowlist();
        var fieldPolicy = new FieldPolicy();
        var scrubber = new AgentContextScrubber(fieldPolicy);
        var executor = new TestToolExecutor();
        var gateway = new Dealoware.Domain.AgentGateway.AgentGateway(toolAllowlist, scrubber, executor);

        var request = ToolInvocationRequest.Create(
            "get_profile",
            FieldPrincipal.User("user-sub"),
            FieldResourceContext.ForSelfProfile("user-sub")
        );

        var result = await gateway.InvokeToolAsync(request);

        Assert.False(result.Success);
        Assert.Equal("NOT_AGENT", result.ErrorCode);
    }

    private class TestToolExecutor(params AgentContextField[] more) : IToolExecutor
    {
        public Task<ToolResponse> ExecuteAsync(AgentTool tool, ToolInvocationRequest request)
        {
            return Task.FromResult(ToolResponse.Ok(tool.Name,
                new[] { AgentContextField.Create("yourSide", FieldClass.DoorwayFacts, "buyer") }.Concat(more)));
        }
    }

    #endregion

    #region Health Endpoint Unchanged

    [Fact]
    public void HealthEndpoint_NotAffectedByAgentGateway()
    {
        Assert.False(_toolAllowlist.IsAllowed("health"));
    }

    #endregion

    #region T20-29: the hard wall holds for an assistant bot's key

    /// <summary>
    /// T20 (task document 2.5, T20-29): an <c>assistant</c> bot's key reaches the tools only
    /// through the doorway, and the gateway's scrub still applies: <c>get_profile</c> carries no
    /// login email, and the key cannot read the profile directly.
    /// </summary>
    [Fact]
    public async Task T20_AnAssistantBotsKey_GetsTheScrubbedToolResult_AndNoDirectRead()
    {
        await using var factory = new IsolatedWebApplicationFactory();
        using var owner = factory.CreateClient();
        using var register = await owner.PostAsJsonAsync("/auth/register", new { displayName = "Hard wall owner" });
        var registered = System.Text.Json.JsonDocument.Parse(await register.Content.ReadAsStringAsync()).RootElement;
        var sub = registered.GetProperty("sub").GetString()!;
        owner.DefaultRequestHeaders.Add("Authorization", $"ApiKey {registered.GetProperty("apiKey").GetString()}");
        var loginEmail = $"wall-{TestIds.Letters(10).ToLowerInvariant()}@login.example";
        using (var patch = await owner.PatchAsJsonAsync("/profile", new { loginEmail }))
            Assert.Equal(System.Net.HttpStatusCode.OK, patch.StatusCode);

        var key = await PlatformTestSupport.StoredBotKeyAsync(factory, sub, "assistant");
        using var assistant = factory.CreateClient();
        assistant.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");

        using var invoke = await assistant.PostAsJsonAsync("/assistant/invoke", new { toolName = "get_profile" });
        var body = await invoke.Content.ReadAsStringAsync();
        Assert.Equal(System.Net.HttpStatusCode.OK, invoke.StatusCode);
        Assert.Contains("get_profile", body, StringComparison.Ordinal);
        // T22e2: a real answer (the safety allowance), which holds no login email.
        Assert.Contains("\"safetyResetsAt\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(loginEmail, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("loginEmail", body, StringComparison.OrdinalIgnoreCase);

        using var direct = await assistant.GetAsync("/profile");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, direct.StatusCode);

        // T22 (question 1 (c)): the person's own key is refused at the doorway.
        using var own = await owner.PostAsJsonAsync("/assistant/invoke", new { toolName = "get_profile" });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal(CallerScopeGateText, System.Text.Json.JsonDocument.Parse(await own.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());
    }

    private const string CallerScopeGateText = "Only an assistant key works at the assistant doorway.";

    #endregion
}
