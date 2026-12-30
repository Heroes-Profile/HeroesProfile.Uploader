using Heroes.ReplayParser;
using Heroesprofile.Uploader.Common;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public class AnalyzerTests
{
    [Theory]
    [InlineData(DataParser.ReplayParseResult.ComputerPlayerFound, UploadStatus.AiDetected)]
    [InlineData(DataParser.ReplayParseResult.TryMeMode, UploadStatus.AiDetected)]
    [InlineData(DataParser.ReplayParseResult.Incomplete, UploadStatus.Incomplete)]
    [InlineData(DataParser.ReplayParseResult.PTRRegion, UploadStatus.PtrRegion)]
    [InlineData(DataParser.ReplayParseResult.PreAlphaWipe, UploadStatus.TooOld)]
    public void Known_parse_results_map_to_a_status(DataParser.ReplayParseResult parseResult, UploadStatus expected)
    {
        Assert.Equal(expected, new Analyzer().GetPreStatus(null, parseResult));
    }

    [Theory]
    [InlineData(GameMode.Brawl, UploadStatus.Brawl)]       // not uploaded, like AI games
    [InlineData(GameMode.QuickMatch, null)]                // uploaded
    [InlineData(GameMode.StormLeague, null)]               // uploaded
    public void Brawls_are_not_uploaded(GameMode gameMode, UploadStatus? expected)
    {
        var replay = new Replay { GameMode = gameMode, ReplayBuild = 97650 };

        Assert.Equal(expected, new Analyzer().GetPreStatus(replay, DataParser.ReplayParseResult.Success));
    }

    [Theory]
    [InlineData(DataParser.ReplayParseResult.UnexpectedResult)]
    [InlineData(DataParser.ReplayParseResult.Exception)]
    [InlineData(DataParser.ReplayParseResult.FileNotFound)]
    [InlineData(DataParser.ReplayParseResult.FileSizeTooLarge)]
    public void Other_parse_failures_get_no_pre_status(DataParser.ReplayParseResult parseResult)
    {
        // Analyze() then marks these UploadError itself, rather than leaving them In progress.
        Assert.Null(new Analyzer().GetPreStatus(null, parseResult));
    }

    [Theory]
    [InlineData(DataParser.ReplayParseResult.UnexpectedResult, 60, true)]  // e.g. an ARAM game with no date in its file
    [InlineData(DataParser.ReplayParseResult.UnexpectedResult, 1, false)]  // the game may still be writing it
    [InlineData(DataParser.ReplayParseResult.Exception, 60, false)]
    [InlineData(DataParser.ReplayParseResult.FileNotFound, 60, false)]
    public void Only_a_replay_read_to_the_end_is_given_up_on(DataParser.ReplayParseResult parseResult, int minutesSinceWritten, bool expected)
    {
        Assert.Equal(expected, Analyzer.NeverUploads(parseResult, TimeSpan.FromMinutes(minutesSinceWritten)));
    }
}
