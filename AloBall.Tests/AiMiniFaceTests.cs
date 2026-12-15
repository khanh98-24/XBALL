using System.Security.Claims;
using AloBall.Web.Controllers;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AloBall.Tests;

public class AiMiniFaceTests
{
    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new HttpClient();
    }

    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"AiMiniFaceTest_{Guid.NewGuid()}")
            .Options;
        return new ApplicationDbContext(options);
    }

    private static UserManager<ApplicationUser> CreateUserManager(ApplicationDbContext db)
    {
        var store = new UserStore<ApplicationUser>(db);
        return new UserManager<ApplicationUser>(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    private static AiMiniFaceService CreateService()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        return new AiMiniFaceService(config, new DummyHttpClientFactory(), NullLogger<AiMiniFaceService>.Instance);
    }

    private static string CreateValidPngDataUrl()
    {
        // Valid PNG magic header + minimal payload > 256 bytes
        var bytes = new byte[512];
        byte[] pngSig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Buffer.BlockCopy(pngSig, 0, bytes, 0, pngSig.Length);
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
    }

    private static AvatarController CreateController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ApplicationUser actingUser)
    {
        var controller = new AvatarController(db, userManager, new TeamAuthorizationService(db), CreateService());
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, actingUser.Id),
                new Claim(ClaimTypes.Name, actingUser.UserName ?? actingUser.Email ?? string.Empty)
            }, "TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return controller;
    }

    [Fact]
    public async Task SaveMiniFace_WithoutRealFaceDetected_Returns422WithExactVietnameseMessage()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var user = new ApplicationUser { Id = "u1_" + Guid.NewGuid(), UserName = "u1@xball.vn", Email = "u1@xball.vn", FullName = "Nguyễn Văn A" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var controller = CreateController(db, userManager, user);

        var res = await controller.SaveMiniFace(new MiniFaceUploadRequest
        {
            FaceDetected = false,
            FaceCount = 0,
            FaceConfidence = 0.0,
            MiniFaceDataUrl = CreateValidPngDataUrl()
        }, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(res);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, obj.StatusCode);
        using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(obj.Value));
        Assert.Equal("Người dùng phải sử dụng ảnh có mặt thật", doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SaveMiniFace_WithValidRealFace_SavesToUserAndSyncsLinkedPlayersAndServesBytes()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var user = new ApplicationUser { Id = "u2_" + Guid.NewGuid(), UserName = "u2@xball.vn", Email = "u2@xball.vn", FullName = "Đoàn Văn Hậu" };
        db.Users.Add(user);

        var team = new Team { Id = Guid.NewGuid(), Name = "KLB FC", Slug = "klb-fc-" + Guid.NewGuid().ToString("N")[..6] };
        db.Teams.Add(team);

        var player = new Player
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            LinkedUserId = user.Id,
            FullName = "Đoàn Văn Hậu",
            Position = "RB",
            PublicPhoto = false
        };
        db.Players.Add(player);
        await db.SaveChangesAsync();

        var controller = CreateController(db, userManager, user);
        var validDataUrl = CreateValidPngDataUrl();

        var res = await controller.SaveMiniFace(new MiniFaceUploadRequest
        {
            FaceDetected = true,
            FaceCount = 1,
            FaceConfidence = 0.94,
            Style = "game3d",
            MiniFaceDataUrl = validDataUrl
        }, CancellationToken.None);

        Assert.IsType<OkObjectResult>(res);

        var refreshedUser = await db.Users.FindAsync(user.Id);
        var refreshedPlayer = await db.Players.FindAsync(player.Id);
        Assert.Equal(validDataUrl, refreshedUser!.AvatarUrl);
        Assert.Equal(validDataUrl, refreshedPlayer!.PhotoUrl);
        Assert.True(refreshedPlayer.PublicPhoto);

        // Verify GET /api/avatar/player/{id} returns valid image bytes
        var avatarFile = await controller.GetPlayerAvatar(player.Id, CancellationToken.None);
        var fileContent = Assert.IsType<FileContentResult>(avatarFile);
        Assert.Equal("image/png", fileContent.ContentType);
        Assert.Equal(512, fileContent.FileContents.Length);
    }

    [Fact]
    public async Task SaveMiniFace_ForAnotherPlayerByNonManager_ReturnsForbid()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var stranger = new ApplicationUser { Id = "stranger_" + Guid.NewGuid(), UserName = "stranger@xball.vn", FullName = "Người Lạ" };
        db.Users.Add(stranger);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Test", Slug = "fc-test-" + Guid.NewGuid().ToString("N")[..6] };
        db.Teams.Add(team);
        var targetPlayer = new Player { Id = Guid.NewGuid(), TeamId = team.Id, FullName = "Cầu Thủ Khác" };
        db.Players.Add(targetPlayer);
        await db.SaveChangesAsync();

        var controller = CreateController(db, userManager, stranger);
        var res = await controller.SaveMiniFace(new MiniFaceUploadRequest
        {
            PlayerId = targetPlayer.Id,
            FaceDetected = true,
            FaceCount = 1,
            FaceConfidence = 0.91,
            MiniFaceDataUrl = CreateValidPngDataUrl()
        }, CancellationToken.None);

        Assert.IsType<ForbidResult>(res);
    }
}
