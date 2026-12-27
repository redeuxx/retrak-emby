using System.Reflection;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Users;
using ReTrak.Configuration;
using ReTrak.Model;
using ReTrak.ScheduledTasks;
using Xunit;

namespace ReTrak.Tests;

public class SyncLibraryTaskTests
{
    /// <summary>
    /// Answers every call to an interface with one function. A null answer becomes the default of the return type.
    /// </summary>
    public class Fake : DispatchProxy
    {
        private Func<MethodInfo, object?[], object?> _answer = (_, _) => null;

        public static T Of<T>(Func<MethodInfo, object?[], object?> answer) where T : class
        {
            var fake = Create<T, Fake>();
            ((Fake)(object)fake)._answer = answer;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!, args ?? []);
    }

    private static object? Json(MethodInfo method, object?[] args)
    {
        if (method.Name == "SerializeToString")
        {
            return JsonSerializer.Serialize(args[0]);
        }

        var type = method.GetGenericArguments()[0];
        var value = JsonSerializer.Deserialize((Stream)args[0]!, type);
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
    }

    [Fact]
    public async Task OnlyAddsAndOnlyForUsersWhoWantIt()
    {
        var wants = new User { Id = Guid.NewGuid(), Name = "wants" };
        var optedOut = new User { Id = Guid.NewGuid(), Name = "opted out" };
        var configuration = new PluginConfiguration
        {
            ReTrakUsers =
            [
                new ReTrakUser { LinkedMbUserId = wants.Id.ToString("N"), AccessToken = "wants", SyncCollection = true },
                new ReTrakUser { LinkedMbUserId = optedOut.Id.ToString("N"), AccessToken = "out", SyncCollection = false }
            ]
        };
        var plugin = new Plugin(
            Fake.Of<IApplicationPaths>((method, _) => method.ReturnType == typeof(string) ? Path.GetTempPath() : null),
            Fake.Of<IXmlSerializer>((_, _) => configuration));
        plugin.SetAttributes("retrak-emby.dll", Path.GetTempPath(), new Version(1, 0));

        var movie = new Movie { Id = Guid.NewGuid(), Name = "Only in Emby", Path = "/media/movie.mkv" };
        movie.SetProviderId(MetadataProviders.Tmdb, "1");

        var requests = new List<string>();
        var http = Fake.Of<IHttpClient>((method, args) =>
        {
            var options = (MediaBrowser.Common.Net.HttpRequestOptions)args[0]!;
            var path = options.Url[(options.Url.IndexOf("/api/", StringComparison.Ordinal) + 4)..].Split('?')[0];
            requests.Add($"{options.RequestHeaders["Authorization"]} {method.Name} {path}");
            var body = method.Name == "Post" ? "{}"
                : path.EndsWith("movies") ? """[{"movie":{"title":"Only on ReTrak","year":2000,"ids":{"tmdb":2}},"physical":false}]"""
                : "[]";
            var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
            return method.Name == "Post" ? Task.FromResult(new HttpResponseInfo { Content = content }) : Task.FromResult<Stream>(content);
        });

        var users = Fake.Of<IUserManager>((method, _) => method.ReturnType == typeof(UserPolicy) ? new UserPolicy() : new[] { wants, optedOut });
        User.UserManager = users;

        var task = new SyncLibraryTask(
            Fake.Of<ILogManager>((_, _) => Fake.Of<ILogger>((method, args) => method.Name == "ErrorException" ? throw new InvalidOperationException("Logged an error", (Exception)args[1]!) : null)),
            Fake.Of<IJsonSerializer>(Json),
            users,
            http,
            null,
            null,
            Fake.Of<ILibraryManager>((_, args) => ((InternalItemsQuery)args[0]!).IncludeItemTypes[0] == "Movie" ? new BaseItem[] { movie } : Array.Empty<BaseItem>()));

        await task.Execute(CancellationToken.None, new Progress<double>());

        // The movie that is only on ReTrak stays
        Assert.Equal(
            ["Bearer wants Get /sync/collection/movies", "Bearer wants Get /sync/collection/shows", "Bearer wants Post /sync/collection"],
            requests);
    }
}
