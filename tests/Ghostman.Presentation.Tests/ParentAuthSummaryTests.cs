using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class ParentAuthSummaryTests
{
    [Fact]
    public void UnsavedRequest_HasExpectedSummary()
    {
        var editor = new RequestEditorViewModel();

        Assert.False(editor.IsStoredInCollection);
        Assert.Equal("This request is not saved in a collection yet. Inherited authorization will take effect once saved into a collection or folder.", editor.ParentAuthSummary);
        Assert.Equal(editor.ParentAuthSummary, editor.Auth.ParentAuthSummary);
    }

    [Fact]
    public void SavedInCollectionRoot_WithBearerAuth_InheritsFromCollection()
    {
        var collection = new Collection { Name = "Shop", Auth = new AuthDef { Type = AuthType.Bearer, Token = "token123" } };
        var request = new RequestDef { Name = "GetItems", Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };

        Assert.True(editor.IsStoredInCollection);
        Assert.Equal("Inheriting Bearer Token from collection 'Shop'.", editor.ParentAuthSummary);
        Assert.Equal(editor.ParentAuthSummary, editor.Auth.ParentAuthSummary);
    }

    [Fact]
    public void SavedInFolder_WithBasicAuth_InheritsFromFolder()
    {
        var collection = new Collection { Name = "Shop" };
        var folder = new Folder { Name = "Admin", Auth = new AuthDef { Type = AuthType.Basic, User = "root" } };
        collection.Folders.Add(folder);
        var request = new RequestDef { Name = "GetUsers", FolderId = folder.Id, Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };
        editor.Request.FolderId = folder.Id;

        Assert.True(editor.IsStoredInCollection);
        Assert.Equal("Inheriting Basic Auth from folder 'Admin'.", editor.ParentAuthSummary);
        Assert.Equal(editor.ParentAuthSummary, editor.Auth.ParentAuthSummary);
    }

    [Fact]
    public void SavedInFolder_InheritsFromCollection_WhenFolderInherits()
    {
        var collection = new Collection { Name = "Shop", Auth = new AuthDef { Type = AuthType.Bearer, Token = "secret" } };
        var folder = new Folder { Name = "Products", Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Folders.Add(folder);
        var request = new RequestDef { Name = "List", FolderId = folder.Id, Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };
        editor.Request.FolderId = folder.Id;

        Assert.Equal("Inheriting Bearer Token from collection 'Shop'.", editor.ParentAuthSummary);
    }

    [Fact]
    public void SavedInFolder_NearestParentSetsNoAuth_ShowsParentFolderSetsNoAuth()
    {
        var collection = new Collection { Name = "Shop", Auth = new AuthDef { Type = AuthType.Bearer, Token = "secret" } };
        var folder = new Folder { Name = "Open", Auth = new AuthDef { Type = AuthType.None } };
        collection.Folders.Add(folder);
        var request = new RequestDef { Name = "PublicInfo", FolderId = folder.Id, Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };
        editor.Request.FolderId = folder.Id;

        Assert.Equal("Parent folder 'Open' sets No Auth. No authorization header will be sent.", editor.ParentAuthSummary);
    }

    [Fact]
    public void SavedInCollectionRoot_CollectionSetsNoAuth_ShowsParentCollectionSetsNoAuth()
    {
        var collection = new Collection { Name = "Shop", Auth = new AuthDef { Type = AuthType.None } };
        var request = new RequestDef { Name = "PublicInfo", Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };

        Assert.Equal("Parent collection 'Shop' sets No Auth. No authorization header will be sent.", editor.ParentAuthSummary);
    }

    [Fact]
    public void SavedInCollection_NoParentAuthConfigured_ShowsNoParentAuthConfigured()
    {
        var collection = new Collection { Name = "Shop", Auth = null };
        var request = new RequestDef { Name = "Req", Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };

        Assert.Equal("No parent auth configured.", editor.ParentAuthSummary);
    }

    [Fact]
    public void MovingFolder_UpdatesParentAuthSummary()
    {
        var collection = new Collection { Name = "Shop", Auth = new AuthDef { Type = AuthType.Bearer, Token = "token" } };
        var folderAdmin = new Folder { Name = "Admin", Auth = new AuthDef { Type = AuthType.Basic, User = "root" } };
        var folderOpen = new Folder { Name = "Open", Auth = new AuthDef { Type = AuthType.None } };
        collection.Folders.Add(folderAdmin);
        collection.Folders.Add(folderOpen);

        var request = new RequestDef { Name = "Req", FolderId = folderAdmin.Id, Auth = new AuthDef { Type = AuthType.Inherit } };
        collection.Requests.Add(request);

        var editor = new RequestEditorViewModel { GetCollection = () => collection, Origin = request };
        editor.Request.FolderId = folderAdmin.Id;
        Assert.Equal("Inheriting Basic Auth from folder 'Admin'.", editor.ParentAuthSummary);

        editor.Request.FolderId = folderOpen.Id;
        Assert.Equal("Parent folder 'Open' sets No Auth. No authorization header will be sent.", editor.ParentAuthSummary);

        editor.Request.FolderId = null;
        Assert.Equal("Inheriting Bearer Token from collection 'Shop'.", editor.ParentAuthSummary);
    }
}
