using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DungeonTable.Tests.Maps;
using DungeonTable.Web.Components.Player;
using DungeonTable.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DungeonTable.Tests.Web;

/// <summary>
/// The compass rose in the projector's corner: north is the top of the map, so the rose turns with the
/// map when the DM turns the projector, and all four letters stay upright on the screen while they go
/// round, so east and west can be read at any turn.
/// </summary>
public sealed partial class PlayerCompassTests : IDisposable
{
    private const string Compass = "<svg class=\"player-compass\"";

    private readonly string maps = Path.Combine(Path.GetTempPath(), "dt-compass-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(0, "0,-35", "35,0", "0,35", "-35,0", "up")]
    [InlineData(1, "35,0", "0,35", "-35,0", "0,-35", "to the right")]
    [InlineData(2, "0,35", "-35,0", "0,-35", "35,0", "down")]
    [InlineData(3, "-35,0", "0,-35", "35,0", "0,35", "to the left")]
    public async Task Each_quarter_turn_of_the_projector_moves_every_letter_a_side_clockwise(
        int turns, string north, string east, string south, string west, string northIs)
    {
        string html = await RenderCompass(turns);
        Dictionary<string, string> letters = LettersOf(html);

        Assert.Equal(north, letters["N"]);
        Assert.Equal(east, letters["E"]);
        Assert.Equal(south, letters["S"]);
        Assert.Equal(west, letters["W"]);
        Assert.Contains($"aria-label=\"Compass: north is {northIs}\"", html, StringComparison.Ordinal);

        // The star's gold point goes round with north.
        Assert.Contains($"<g transform=\"rotate({turns * 90})\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_letters_stay_upright_on_the_screen_and_north_alone_is_gold()
    {
        string html = await RenderCompass(1);

        Assert.DoesNotMatch(TurnedLetter(), html);
        Assert.Equal("N", Assert.Single(GoldLetter().Matches(html)).Groups[1].Value);
    }

    [Theory]
    [InlineData(5, "35,0")]
    [InlineData(-1, "-35,0")]
    [InlineData(-6, "0,35")]
    public async Task Any_number_of_turns_is_taken_round_the_four(int turns, string north)
    {
        string html = await RenderCompass(turns);

        Assert.Equal(north, LettersOf(html)["N"]);
    }

    [Fact]
    public async Task The_projector_shows_the_rose_in_its_own_corner_turned_as_the_map_is()
    {
        using WebApplicationFactory<Program> factory = Factory(SamplePack.Maps);
        using HttpClient client = Client(factory);
        factory.Services.GetRequiredService<SessionState>().TurnPlayerView();

        string html = await client.GetStringAsync("/player", CancellationToken.None);

        int turned = html.IndexOf("<div class=\"player-turn turn-1\"", StringComparison.Ordinal);
        int compass = html.IndexOf(Compass, StringComparison.Ordinal);
        Assert.True(turned >= 0, "No turned box on the page.");
        Assert.True(compass > turned, "No compass after the map.");
        Assert.Contains("aria-label=\"Compass: north is to the right\"", html, StringComparison.Ordinal);

        // Outside the turned box, or it would be turned twice and leave its corner: every box opened
        // from the turned one on is closed again before the rose.
        string between = html[turned..compass];
        Assert.Equal(OpenedBox().Count(between), ClosedBox().Count(between));
    }

    [Fact]
    public async Task No_rose_before_there_is_a_map_to_point_over()
    {
        Directory.CreateDirectory(maps);
        using WebApplicationFactory<Program> factory = Factory(maps);
        using HttpClient client = Client(factory);

        string html = await client.GetStringAsync("/player", CancellationToken.None);

        Assert.Contains("The mists have not yet parted", html, StringComparison.Ordinal);
        Assert.DoesNotContain(Compass, html, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(maps))
        {
            Directory.Delete(maps, recursive: true);
        }
    }

    // A letter turned with the map instead of standing upright.
    [GeneratedRegex("<text [^>]*(transform|rotate)")]
    private static partial Regex TurnedLetter();

    [GeneratedRegex("<text [^>]*fill=\"#f5c542\"[^>]*>([NESW])</text>")]
    private static partial Regex GoldLetter();

    [GeneratedRegex("<div[ >]")]
    private static partial Regex OpenedBox();

    [GeneratedRegex("</div>")]
    private static partial Regex ClosedBox();

    [GeneratedRegex("<text x=\"(-?\\d+)\" y=\"(-?\\d+)\"[^>]*>([NESW])</text>")]
    private static partial Regex Letter();

    private static Dictionary<string, string> LettersOf(string html)
    {
        var letters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Letter().Matches(html))
        {
            letters.Add(match.Groups[3].Value, match.Groups[1].Value + "," + match.Groups[2].Value);
        }

        Assert.Equal(4, letters.Count);
        return letters;
    }

    private static async Task<string> RenderCompass(int turns)
    {
        await using ServiceProvider provider = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var parameters = new Dictionary<string, object> { [nameof(PlayerCompass.Turns)] = turns };

        string html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            HtmlRootComponent output = await renderer.RenderComponentAsync<PlayerCompass>(ParameterView.FromDictionary(parameters));
            return output.ToHtmlString();
        });

        // The drawing only: the rose carries its own style block.
        int element = html.IndexOf(Compass, StringComparison.Ordinal);
        Assert.True(element >= 0, "No compass was drawn.");
        return html[element..];
    }

    private static WebApplicationFactory<Program> Factory(string mapsRoot) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            SamplePack.Serve(builder);
            builder.UseSetting("Maps:Root", mapsRoot);
            builder.UseSetting("Auth:Passphrase", MapServingFixture.Passphrase);
        });

    private static HttpClient Client(WebApplicationFactory<Program> factory)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($":{MapServingFixture.Passphrase}")));
        return client;
    }
}
