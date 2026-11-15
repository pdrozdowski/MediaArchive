using System.Security.Cryptography;
using MediaArchive.Core;

namespace MediaArchive.Tests;

public sealed class ArchiveCandidateIndexTests
{
    [Fact]
    public void LargeUniqueCandidateSetVisitsOnlyMatchingContentBuckets()
    {
        const int count = 100_000;
        var hashes = Enumerable.Range(0, count)
            .Select(index => Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(index))))
            .ToArray();
        var index = new ArchiveCandidateIndex();
        for (var i = 0; i < count; i++)
            index.Add(new($"candidate-{i}", i + 1, hashes[i]));

        long matchingCandidatesVisited = 0;
        for (var i = 0; i < count; i++)
        {
            var matches = index.Find(i + 1, hashes[i].ToLowerInvariant());
            Assert.Single(matches);
            matchingCandidatesVisited += matches.Count;
        }

        Assert.Equal(count, matchingCandidatesVisited);
        Assert.Empty(index.Find(count + 1, hashes[0]));
    }

    [Fact]
    public void CandidateIndexRetainsAllPathsForSameSizeAndHash()
    {
        var index = new ArchiveCandidateIndex();
        var hash = new string('A', 64);
        index.Add(new("first.jpg", 3, hash));
        index.Add(new("second.jpg", 3, hash.ToLowerInvariant()));

        var matches = index.Find(3, hash);

        Assert.Equal(new[] { "first.jpg", "second.jpg" }, matches.Select(candidate => candidate.Path));
    }
}
