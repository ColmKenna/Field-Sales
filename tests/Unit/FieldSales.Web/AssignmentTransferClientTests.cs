using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class AssignmentTransferClientTests
{
    [Theory]
    [InlineData("valid")] [InlineData("wrong-rep")] [InlineData("negative")]
    [InlineData("duplicate")] [InlineData("foreign-parent")] [InlineData("invalid-level")] [InlineData("null-child")]
    [InlineData("duplicate-child")] [InlineData("wrong-total")] [InlineData("bad-owner")]
    [InlineData("missing-selection")] [InlineData("child-with-children")] [InlineData("wrong-level")]
    [InlineData("town-with-children")] [InlineData("null-children")] [InlineData("null-context")]
    [InlineData("blank-name")] [InlineData("empty-assignment-id")]
    public async Task U3_TypedReviewRejectsMalformedResponses(string kind)
    {
        var id=Guid.NewGuid(); var child=new TransferScope(new(id,new(TerritoryLevel.Town,Guid.NewGuid())),"Bray",false,1,null,[]);
        var parent=new TransferScope(new(id,new(TerritoryLevel.County,Guid.NewGuid())),"Wicklow",false,1,null,[child]);
        var review=new TransferReview(new("colm","Colm"),[new("ciara","Ciara")],[parent]);
        review=kind switch
        {
            "wrong-rep"=>review with {SourceRep=new("other","Other")},
            "negative"=>review with {Assignments=[parent with {Locations=-1}]},
            "duplicate"=>review with {Assignments=[parent,parent]},
            "duplicate-child" => review with { Assignments = [parent with { Locations = 2, Children = [child, child] }] },
            "wrong-total" => review with { Assignments = [parent with { Locations = 2 }] },
            "bad-owner" => review with { Assignments = [parent with { Children = [child with { AssignedTo = new("", "Ciara") }] }] },
            "missing-selection" => review with { Assignments = [parent with { Selection = null! }] },
            "child-with-children" => review with { Assignments = [parent with { Children = [child with { Children = [child] }] }] },
            "wrong-level" => review with { Assignments = [parent with { Children = [child with { Selection = parent.Selection }] }] },
            "town-with-children" => review with { Assignments = [child with { Children = [new(new(id, new(TerritoryLevel.Location, Guid.NewGuid())), "Shop", false, 1, null, [])] }] },
            "null-children" => review with { Assignments = [parent with { Children = null! }] },
            "null-context" => review with { Assignments = [parent with { Context = null! }] },
            "blank-name" => review with { Assignments = [parent with { Name = " " }] },
            "empty-assignment-id" => review with { Assignments = [parent with { Selection = parent.Selection with { AssignmentId = Guid.Empty } }] },
            "foreign-parent"=>review with {Assignments=[parent with {Children=[child with {Selection=child.Selection with {AssignmentId=Guid.NewGuid()}}]}]},
            "invalid-level"=>review with {Assignments=[parent with {Selection=parent.Selection with {Target=new((TerritoryLevel)999,Guid.NewGuid())}}]},
            "null-child"=>review with {Assignments=[parent with {Children=[null!]}]}, _=>review
        };
        using var handler=new Reply(review,"/coverage/transfers/review"); using var host=new StaffApiTestHost(handler);
        var client=host.CreateCoverageClient();
        var result=await client.TransferReviewAsync("colm",default);
        Assert.Equal(kind=="valid"?HttpStatusCode.OK:HttpStatusCode.ServiceUnavailable,result.Status);
    }

    [Theory]
    [InlineData("valid")] [InlineData("missing-notices")] [InlineData("missing-assignments")] [InlineData("incorrect-total")] [InlineData("wrong-action")]
    public async Task U3_TypedTransferPreviewRequiresCompleteImpact(string kind)
    {
        var preview=new AssignmentImpactDetails("proof","Transfer","Selected","Ciara",0,[],TransferNotices:[],TransferredAssignments:["Wicklow (County)"]);
        preview=kind switch {"missing-notices"=>preview with {TransferNotices=null},"missing-assignments"=>preview with {TransferredAssignments=null},"wrong-action"=>preview with {Action="Add"},"incorrect-total"=>preview with {ChangedLocations=1},_=>preview};
        using var handler=new Reply(preview,"/coverage/transfers/preview"); using var host=new StaffApiTestHost(handler);
        var client=host.CreateCoverageClient();
        var result=await client.PreviewTransferAsync(new("colm","ciara",[]),default);
        Assert.Equal(kind=="valid"?HttpStatusCode.OK:HttpStatusCode.ServiceUnavailable,result.Status);
    }

    [Theory]
    [InlineData("valid-add")] [InlineData("valid-remove")] [InlineData("valid-transfer")]
    [InlineData("blank-proof")] [InlineData("unknown-action")] [InlineData("blank-target")] [InlineData("blank-rep")]
    [InlineData("null-notices")] [InlineData("blank-notice")] [InlineData("empty-transferred")] [InlineData("blank-transferred")]
    [InlineData("negative-count")] [InlineData("null-groups")] [InlineData("null-group")] [InlineData("blank-sentence")]
    [InlineData("null-locations")] [InlineData("empty-locations")] [InlineData("null-location")]
    [InlineData("empty-location-id")] [InlineData("blank-location-name")] [InlineData("invalid-previous-owner")] [InlineData("invalid-new-owner")]
    [InlineData("count-mismatch")] [InlineData("duplicate-location")]
    public async Task Should_FailClosed_When_ImpactPreviewHasMalformedFields(string kind)
    {
        Guid locationId = Guid.NewGuid(), townId = Guid.NewGuid();
        var previousOwner = new ImpactOwnerDetails(new("colm", "Colm"), new(TerritoryLevel.Town, townId), "Bray");
        var newOwner = new ImpactOwnerDetails(new("ciara", "Ciara"), new(TerritoryLevel.Town, townId), "Bray");
        var location = new ImpactLocationDetails(locationId, "Murphy's Pharmacy", previousOwner, newOwner);
        var group = new AssignmentImpactGroup("Colm", "Ciara", "1 location moves to Ciara", [location]);
        var preview = new AssignmentImpactDetails("proof", "Add", "Bray", "Ciara", 1, [group]);
        preview = kind switch
        {
            "valid-remove" => preview with { Action = "Remove" },
            "valid-transfer" => preview with { Action = "Transfer", TransferNotices = ["Carve-out stays"], TransferredAssignments = ["Bray (Town)"] },
            "blank-proof" => preview with { Proof = " " },
            "unknown-action" => preview with { Action = "Swap" },
            "blank-target" => preview with { TargetName = " " },
            "blank-rep" => preview with { RepName = " " },
            "null-notices" => preview with { Action = "Transfer", TransferNotices = null, TransferredAssignments = ["Bray (Town)"] },
            "blank-notice" => preview with { Action = "Transfer", TransferNotices = [" "], TransferredAssignments = ["Bray (Town)"] },
            "empty-transferred" => preview with { Action = "Transfer", TransferNotices = [], TransferredAssignments = [] },
            "blank-transferred" => preview with { Action = "Transfer", TransferNotices = [], TransferredAssignments = [" "] },
            "negative-count" => preview with { ChangedLocations = -1, Groups = [] },
            "null-groups" => preview with { Groups = null! },
            "null-group" => preview with { Groups = [null!] },
            "blank-sentence" => preview with { Groups = [group with { Sentence = " " }] },
            "null-locations" => preview with { Groups = [group with { Locations = null! }] },
            "empty-locations" => preview with { ChangedLocations = 0, Groups = [group with { Locations = [] }] },
            "null-location" => preview with { Groups = [group with { Locations = [null!] }] },
            "empty-location-id" => preview with { Groups = [group with { Locations = [location with { LocationId = Guid.Empty }] }] },
            "blank-location-name" => preview with { Groups = [group with { Locations = [location with { Name = " " }] }] },
            "invalid-previous-owner" => preview with { Groups = [group with { Locations = [location with { PreviousOwner = previousOwner with { SourceName = " " } }] }] },
            "invalid-new-owner" => preview with { Groups = [group with { Locations = [location with { NewOwner = newOwner with { SourceName = " " } }] }] },
            "count-mismatch" => preview with { ChangedLocations = 2 },
            "duplicate-location" => preview with { ChangedLocations = 2, Groups = [group with { Locations = [location, location] }] },
            _ => preview
        };
        using var handler = new Reply(preview, "/coverage/assignments/preview");
        using var host = new StaffApiTestHost(handler);
        var result = await host.CreateCoverageClient().PreviewAddAsync(new("ciara", new(TerritoryLevel.Town, townId)), default);
        bool valid = kind is "valid-add" or "valid-remove" or "valid-transfer";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (!valid) Assert.Null(result.Value);
    }
    [Theory]
    [InlineData(true,1,HttpStatusCode.OK)] [InlineData(false,1,HttpStatusCode.ServiceUnavailable)] [InlineData(true,-1,HttpStatusCode.ServiceUnavailable)]
    public async Task U3_TypedSaveValidatesReceipt(bool saved,int count,HttpStatusCode expected)
    {
        using var handler=new Reply(new CoverageMutationResult(saved,count),"/coverage/transfers"); using var host=new StaffApiTestHost(handler);
        var client=host.CreateCoverageClient();
        var result=await client.SaveTransferAsync(new("colm","ciara",[]),default); Assert.Equal(expected,result.Status);
    }
    [Theory]
    [InlineData("valid")] [InlineData("wrong-receiver")] [InlineData("self")]
    [InlineData("duplicate")] [InlineData("invalid-source")]
    public async Task Should_RejectMalformedSourceChoices_When_LoadingTakeOver(string kind)
    {
        var choices = new TransferSourceOptions(new("receiver", "Niamh"), [new("colm", "Colm")]);
        choices = kind switch
        {
            "wrong-receiver" => choices with { ReceivingRep = new("other", "Other") },
            "self" => choices with { GivingReps = [choices.ReceivingRep] },
            "duplicate" => choices with { GivingReps = [new("colm", "Colm"), new("colm", "Colm")] },
            "invalid-source" => choices with { GivingReps = [new("", "Colm")] }, _ => choices
        };
        using var handler = new Reply(choices, "/coverage/transfers/sources");
        using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.TransferSourcesAsync("receiver", default);
        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
    }

    [Theory]
    [InlineData("valid")] [InlineData("no-holder")]
    [InlineData("null-reps")] [InlineData("null-targets")] [InlineData("null-assignments")]
    [InlineData("null-target-row")] [InlineData("null-target")] [InlineData("invalid-level")] [InlineData("empty-unit")]
    [InlineData("blank-target-name")] [InlineData("blank-target-label")]
    [InlineData("empty-id")] [InlineData("invalid-rep")] [InlineData("duplicate-target")]
    [InlineData("null-assignment-row")] [InlineData("null-assignment")] [InlineData("empty-assignment-id")]
    [InlineData("blank-assignment-name")] [InlineData("blank-assignment-version")]
    public async Task Should_RejectMalformedHolderChoices_When_LoadingAssignmentOptions(string kind)
    {
        Guid townId = Guid.NewGuid();
        var target = new CoverageTargetChoice(new(TerritoryLevel.Town, townId), "Rathdrum", "Rathdrum — Aoife's", new(Guid.NewGuid(), new("aoife", "Aoife")));
        var assignment = new AssignedTerritoryDetails(new(Guid.NewGuid(), "receiver", new(TerritoryLevel.Town, townId), "v1"), "Rathdrum");
        var choices = new AssignmentReviewOptions([new("receiver", "Niamh")], [target], [assignment]);
        choices = kind switch
        {
            "no-holder" => choices with { Targets = [target with { Holder = null }] },
            "null-reps" => choices with { Reps = null! },
            "null-targets" => choices with { Targets = null! },
            "null-assignments" => choices with { Assignments = null! },
            "null-target-row" => choices with { Targets = [null!] },
            "null-target" => choices with { Targets = [target with { Target = null! }] },
            "invalid-level" => choices with { Targets = [target with { Target = new((TerritoryLevel)999, townId) }] },
            "empty-unit" => choices with { Targets = [target with { Target = new(TerritoryLevel.Town, Guid.Empty) }] },
            "blank-target-name" => choices with { Targets = [target with { Name = " " }] },
            "blank-target-label" => choices with { Targets = [target with { Label = " " }] },
            "empty-id" => choices with { Targets = [target with { Holder = target.Holder! with { AssignmentId = Guid.Empty } }] },
            "invalid-rep" => choices with { Targets = [target with { Holder = target.Holder! with { Rep = new("", "Aoife") } }] },
            "duplicate-target" => choices with { Targets = [target, target] },
            "null-assignment-row" => choices with { Assignments = [null!] },
            "null-assignment" => choices with { Assignments = [assignment with { Assignment = null! }] },
            "empty-assignment-id" => choices with { Assignments = [assignment with { Assignment = assignment.Assignment with { Id = Guid.Empty } }] },
            "blank-assignment-name" => choices with { Assignments = [assignment with { Name = " " }] },
            "blank-assignment-version" => choices with { Assignments = [assignment with { Assignment = assignment.Assignment with { Version = " " } }] },
            _ => choices
        };
        using var handler = new Reply(choices, "/coverage/assignment-options");
        using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.OptionsAsync("receiver", default);
        Assert.Equal(kind is "valid" or "no-holder" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
    }

    [Theory]
    [InlineData("valid", HttpStatusCode.Conflict)]
    [InlineData("wrong-action", HttpStatusCode.ServiceUnavailable)]
    [InlineData("invalid-proof", HttpStatusCode.ServiceUnavailable)]
    public async Task Should_OnlyOfferAUsableTransferPreview_When_TheSaveConflicts(string kind, HttpStatusCode expected)
    {
        var preview = new AssignmentImpactDetails("new-proof", "Transfer", "Selected", "Ciara", 0, [],
            TransferNotices: [], TransferredAssignments: ["Wicklow (County)"]);
        preview = kind switch
        {
            "wrong-action" => new("new-proof", "Add", "Bray", "Ciara", 0, []),
            "invalid-proof" => preview with { Proof = "" },
            _ => preview
        };
        var error = new CoverageError("Review again.", "PreviewProof", preview);
        using var handler = new Reply(error, "/coverage/transfers", HttpStatusCode.Conflict);
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().SaveTransferAsync(new("colm", "ciara", []), default);

        Assert.Equal(expected, result.Status);
        Assert.Equal(1, handler.Calls);
        if (kind == "valid")
        {
            Assert.False(result.Value!.Saved);
            Assert.Equal("new-proof", result.Value.Preview!.Proof);
            Assert.Equal((error.Error, error.Field), (result.Error, result.Field));
        }
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Should_PreserveTheStatusWithoutRequiringATransferReceipt_When_SavingAnAssignment(HttpStatusCode status)
    {
        var error = new CoverageError("Choose a rep.", "RepSubject");
        using var handler = new Reply(status == HttpStatusCode.BadRequest ? error : null, "/coverage/assignments", status);
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().SaveAddAsync(new("ciara", new(TerritoryLevel.Town, Guid.NewGuid())), default);

        Assert.Equal(status, result.Status);
        Assert.Equal(1, handler.Calls);
        if (status == HttpStatusCode.NoContent) Assert.True(result.Value!.Saved);
        else if (status == HttpStatusCode.BadRequest)
        {
            Assert.False(result.Value!.Saved);
            Assert.Null(result.Value.Preview);
            Assert.Equal((error.Error, error.Field), (result.Error, result.Field));
        }
        else Assert.Null(result.Value);
    }

    [Fact]
    public async Task Should_ReportUnavailableWithoutRetrying_When_TheTransferReceiptIsEmpty()
    {
        using var handler = new Reply(null, "/coverage/transfers");
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().SaveTransferAsync(new("colm", "ciara", []), default);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Null(result.Value);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Should_ReturnTheRevisedRemovalPreview_When_AnAssignmentHasChanged()
    {
        Guid id = Guid.NewGuid();
        var preview = new AssignmentImpactDetails("revised", "Remove", "Bray", "Ciara", 0, []);
        var error = new CoverageError("Review again.", Preview: preview);
        using var handler = new Reply(error, $"/coverage/assignments/{id}/remove", HttpStatusCode.Conflict);
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().SaveRemoveAsync(id, new("v1"), default);

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.False(result.Value!.Saved);
        Assert.Equal("revised", result.Value.Preview!.Proof);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Should_PreserveTheRefusalWithoutAPreview_When_TheApiReturnsJsonNull()
    {
        using var handler = new Reply(JsonSerializer.SerializeToElement<CoverageError?>(null), "/coverage/transfers", HttpStatusCode.Conflict);
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().SaveTransferAsync(new("colm", "ciara", []), default);

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Equal(new AssignmentSaveResult(false), result.Value);
        Assert.Null(result.Error);
        Assert.Null(result.Field);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_PropagateOnlyCallerCancellation_When_ASaveIsInterrupted(bool callerCancelled)
    {
        using CancellationTokenSource caller = new();
        using var handler = new InterruptedSave(callerCancelled ? caller : null);
        using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();

        var save = client.SaveTransferAsync(new("colm", "ciara", []), caller.Token);

        if (callerCancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
        else Assert.Equal(HttpStatusCode.ServiceUnavailable, (await save).Status);
        Assert.Equal(1, handler.Calls);
    }

    private sealed class InterruptedSave(CancellationTokenSource? caller) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            caller?.Cancel();
            ct.ThrowIfCancellationRequested();
            throw new TaskCanceledException("Timed out", new TimeoutException());
        }
    }

    private sealed class Reply(object? value, string path, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(path, request.RequestUri!.AbsolutePath);
            Assert.Equal("server-held-access-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(status) { Content = value is null ? null : JsonContent.Create(value) });
        }
    }
}
