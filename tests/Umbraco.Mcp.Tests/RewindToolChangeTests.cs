using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;
using Umbraco.Mcp.Rewind;

namespace Umbraco.Mcp.Tests;

public class RewindToolChangeTests
{
    private const string Forms = "/umbraco/forms/management/api/v1";
    private const string Engage = "/umbraco/engage/management/api/v1";
    private const string Cms = "/umbraco/management/api/v1";
    private static readonly Guid Form = Guid.NewGuid();

    private sealed record Body(object? Id = null, string? Name = null, string? Title = null);

    private static RewindToolChange? Of(
        string tool,
        string method,
        string path,
        IActionResult? result = null,
        bool followed = false,
        params (string Name, object? Value)[] arguments) =>
        RewindToolChange.Of(
            tool, method, path, arguments.ToDictionary(a => a.Name, a => a.Value), result ?? new OkResult(), followed);

    [Test]
    public void An_update_names_the_product_the_tool_and_the_item()
    {
        RewindToolChange change = Of(
            "forms--update-form", "PUT", $"{Forms}/form/{Form}", arguments: [("id", Form), ("model", new Body(Name: " Contact "))])!;

        Assert.That(
            (change.Product, change.Tool, change.Key, change.Name, change.What),
            Is.EqualTo(("forms", "update-form", Form, "Contact", RewindWhat.Edited)));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("update-form")]
    [TestCase("forms--")]
    [TestCase("forms--Update form")]
    [TestCase("forms--<b>")]
    public void Anything_but_a_tool_name_is_not_listed(string? tool) =>
        Assert.That(Of(tool!, "PUT", $"{Forms}/form/{Form}"), Is.Null);

    [TestCase("GET")]
    [TestCase("HEAD")]
    [TestCase("OPTIONS")]
    public void A_read_is_not_listed(string method) =>
        Assert.That(Of("forms--update-form", method, $"{Forms}/form/{Form}"), Is.Null);

    [Test]
    public void A_refused_or_failed_call_is_not_listed()
    {
        Assert.That(Of("forms--update-form", "PUT", $"{Forms}/form/{Form}", new NotFoundResult()), Is.Null);
        Assert.That(Of("forms--update-form", "PUT", $"{Forms}/form/{Form}", new BadRequestObjectResult("no")), Is.Null);
        Assert.That(
            Of("forms--update-form", "PUT", $"{Forms}/form/{Form}", new ObjectResult(new ProblemDetails { Status = 409 })), Is.Null);
    }

    [TestCase("cms--create-media", "/temporary-file")]
    [TestCase("cms--update-document", "/document/x/validate")]
    [TestCase("automate--import-automation", "/automations/import/validate")]
    [TestCase("automate--create-connection", "/connections/x/test")]
    public void A_step_that_changes_nothing_is_not_listed(string tool, string path) =>
        Assert.That(Of(tool, "POST", Cms + path), Is.Null);

    [Test]
    public void What_the_CMS_recorder_followed_is_not_listed_twice()
    {
        Assert.That(Of("cms--update-document", "PUT", $"{Cms}/document/{Form}", followed: true), Is.Null);
        Assert.That(Of("cms--publish-document-with-descendants", "PUT", $"{Cms}/document/{Form}/publish-with-descendants"), Is.Null);
        // Sorting raises a save that leaves nothing to record.
        Assert.That(Of("cms--sort-document-children", "PUT", $"{Cms}/document/sort", followed: true), Is.Not.Null);
        // Another product's change is its own, also when it saved something in the CMS.
        Assert.That(Of("automate--trigger-automation", "POST", "/umbraco/automate/management/api/v1/automations/x/trigger", followed: true), Is.Not.Null);
    }

    [Test]
    public void A_created_item_is_the_one_in_the_answer()
    {
        var made = Guid.NewGuid();
        RewindToolChange created = Of(
            "forms--create-form", "POST", $"{Forms}/form",
            new CreatedAtActionResult("Get", "Form", new { id = made }, null), arguments: [("model", new Body(Name: "Contact"))])!;
        RewindToolChange copied = Of(
            "forms--copy-form", "POST", $"{Forms}/form/{Form}/copy", new OkObjectResult(new Body(made, "Contact (copy)")), arguments: [("id", Form)])!;

        Assert.That((created.Key, created.Name, created.What), Is.EqualTo((made, "Contact", RewindWhat.Created)));
        Assert.That((copied.Key, copied.Name, copied.What), Is.EqualTo((made, "Contact (copy)", RewindWhat.Created)));
    }

    [Test]
    public void A_numbered_item_is_the_same_one_in_every_call_and_not_another_kind_with_that_number()
    {
        RewindToolChange created = Of(
            "engage--post-persona", "POST", $"{Engage}/persona", new OkObjectResult(new Body(3)), arguments: [("model", new Body(0, Title: "Buyer"))])!;
        RewindToolChange updated = Of("engage--post-persona", "POST", $"{Engage}/persona", arguments: [("model", new Body(3, Title: "Buyer"))])!;
        RewindToolChange deleted = Of("engage--delete-persona", "DELETE", $"{Engage}/persona", arguments: [("id", 3)])!;
        RewindToolChange goal = Of("engage--post-goal", "POST", $"{Engage}/goal", arguments: [("model", new Body(3))])!;

        Assert.That((created.What, updated.What, deleted.What), Is.EqualTo((RewindWhat.Created, RewindWhat.Edited, RewindWhat.Deleted)));
        Assert.That(created.Name, Is.EqualTo("Buyer"));
        Assert.That(new[] { updated.Key, deleted.Key }, Is.All.EqualTo(created.Key));
        Assert.That(goal.Key, Is.Not.EqualTo(created.Key));
    }

    [Test]
    public void A_file_is_the_same_item_with_and_without_the_leading_slash()
    {
        RewindToolChange created = RewindToolChange.Of(
            "cms--create-partial-view", "POST", $"{Cms}/partial-view", new Dictionary<string, object?> { ["model"] = new Body(Name: "a.cshtml") },
            new OkResult(), followed: false, generated: "a.cshtml")!;
        RewindToolChange deleted = Of(
            "cms--delete-partial-view", "DELETE", $"{Cms}/partial-view/%2Fa.cshtml", arguments: [("path", "%2Fa.cshtml")])!;

        Assert.That((created.What, created.Name), Is.EqualTo((RewindWhat.Created, "a.cshtml")));
        Assert.That((deleted.Key, deleted.Name), Is.EqualTo((created.Key, "a.cshtml")));
    }

    private sealed record Numbered(int Id, Guid Unique, string? Title = null);

    [Test]
    public void An_item_with_a_number_and_a_GUID_goes_by_the_GUID()
    {
        var unique = Guid.NewGuid();
        RewindToolChange created = Of(
            "engage--post-persona", "POST", $"{Engage}/persona", new OkObjectResult(new Numbered(3, unique)), arguments: [("model", new Numbered(0, Guid.Empty, "Buyer"))])!;
        RewindToolChange updated = Of(
            "engage--post-persona", "POST", $"{Engage}/persona", new OkObjectResult(new Numbered(3, unique)), arguments: [("model", new Numbered(3, Guid.Empty, "Buyer"))])!;
        RewindToolChange deleted = Of("engage--delete-persona", "DELETE", $"{Engage}/persona", arguments: [("id", unique)])!;

        Assert.That(new[] { created.Key, updated.Key, deleted.Key }, Is.All.EqualTo(unique));
        Assert.That((created.What, updated.What), Is.EqualTo((RewindWhat.Created, RewindWhat.Edited)));
    }

    [TestCase("forms--delete-form-permanently", "DELETE", "/form/{id}/permanent", RewindWhat.Deleted)]
    [TestCase("forms--delete-form", "DELETE", "/form/{id}", RewindWhat.Deleted)]
    [TestCase("cms--delete-document-public-access", "DELETE", "/document/{id}/public-access", RewindWhat.Edited)]
    [TestCase("forms--delete-form-field", "PUT", "/form/{id}", RewindWhat.Edited)]
    [TestCase("forms--move-form", "PUT", "/form/{id}/move", RewindWhat.Moved)]
    [TestCase("forms--restore-form", "PUT", "/form/{id}/restore", RewindWhat.Moved)]
    [TestCase("automate--publish-automation", "POST", "/automations/{id}/publish", RewindWhat.Published)]
    [TestCase("automate--unpublish-automation", "POST", "/automations/{id}/unpublish", RewindWhat.Unpublished)]
    public void Says_what_was_done(string tool, string method, string path, RewindWhat what) =>
        Assert.That(Of(tool, method, Forms + path.Replace("{id}", Form.ToString()), arguments: [("id", Form)])!.What, Is.EqualTo(what));

    [Test]
    public void The_most_specific_id_counts_and_a_parent_does_not()
    {
        var group = Guid.NewGuid();

        Assert.That(
            Of("automate--update-workspace-group", "PUT", $"/api/v1/workspaces/{Form}/groups/{group}", arguments: [("id", Form), ("groupId", group)])!.Key,
            Is.EqualTo(group));
        Assert.That(
            Of("cms--move-x", "PUT", $"/api/v1/x/{Form}/move", arguments: [("id", Form), ("parentId", group)])!.Key,
            Is.EqualTo(Form));
    }

    [Test]
    public void A_file_is_named_by_its_path() =>
        Assert.That(
            Of("cms--update-stylesheet", "PUT", $"{Cms}/stylesheet/%2Fsite.css", arguments: [("path", "%2Fcss%2Fsite.css")])!.Name,
            Is.EqualTo("css/site.css"));

    [TestCase("cms--create-member", "/umbraco/management/api/v1/member", "Member")]
    [TestCase("cms--upload-user-avatar-by-id", "/umbraco/management/api/v1/user/x/avatar", "User avatar by id")]
    [TestCase("forms--update-record", "/umbraco/forms/management/api/v1/form/x/record/y", "Record")]
    public void Names_of_people_are_not_kept(string tool, string path, string label)
    {
        RewindToolChange change = Of(
            tool, "POST", path, new OkObjectResult(new Body(Guid.NewGuid(), "Jane Doe")), arguments: [("model", new Body(Name: "Jane Doe"))])!;

        Assert.That((change.Name, change.Label, change.MayName), Is.EqualTo(((string?)null, label, false)));
    }

    [Test]
    public void Without_an_id_the_same_tool_is_one_entry()
    {
        RewindToolChange first = Of("engage--post-main-switch-turn-on", "POST", $"{Engage}/main-switch/turn-on")!;
        RewindToolChange again = Of("engage--post-main-switch-turn-on", "POST", $"{Engage}/main-switch/turn-on")!;

        Assert.That(again.Key, Is.EqualTo(first.Key));
        Assert.That((first.Name, first.Label), Is.EqualTo(((string?)null, "Main switch turn on")));
    }
}
