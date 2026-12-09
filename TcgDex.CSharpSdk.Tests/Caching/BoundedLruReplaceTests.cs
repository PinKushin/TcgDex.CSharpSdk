namespace TcgDex.Tests.Caching;

using TcgDex.Caching;

/// <summary>
/// Storing a key that another write or removal touches between the steps of
/// <c>Set</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>There is deliberately no concurrency test here, and that is a finding
/// rather than an omission.</b> The race this guards — a removal landing between
/// a failed <c>TryAdd</c> and the write that follows — was reported as losing
/// count "permanently and unboundedly", making <c>MaxEntries</c> stop bounding
/// memory. When first checked it did not: <c>Evict</c> then re-derived the
/// counter from the dictionary, so every eviction wiped whatever drift had built
/// up. That is no longer true. <c>Evict</c> now moves the counter only by what it
/// removed (see the remarks on <c>BoundedLru</c>), so drift would no longer
/// self-correct, and the retry loop in <c>Set</c> is what prevents it.
/// </para>
/// <para>
/// A concurrency test was written for it and deleted after the manipulation
/// harness reported it INSENSITIVE: reintroducing the defect left it green. The
/// effect is below the resolution of anything observable from outside — each
/// occurrence costs one entry, the window is a few instructions wide, and
/// eviction then erased the evidence. An insensitive test is worse than no test,
/// because it reads as evidence.
/// </para>
/// <para>
/// The fix was kept then as a tidiness fix, at the cost of one retry loop. Under
/// the current <c>Evict</c> it is what keeps the counter honest.
/// </para>
/// <para>
/// The one interleaving tested here is driven without threads: a key whose
/// hash runs the second writer from inside the dictionary call, so the order
/// of events is fixed rather than left to the scheduler.
/// </para>
/// </remarks>
[TestFixture]
public sealed class BoundedLruReplaceTests
{
    [Test]
    public void StoringAKeyAfterRemovingIt_KeepsOneEntryWithTheLatestValue()
    {
        // Replace-after-remove semantics, single-threaded: the ordinary path
        // through the retry loop. It cannot detect the race above — both the
        // fixed and the broken implementation land here — so it is named for
        // what it actually measures.
        BoundedLru<string, int> lru = new(4);

        for (int i = 0; i < 50; i++)
        {
            lru.Set("k", i);
            lru.Remove("k");
            lru.Set("k", i);
        }

        lru.Count.ShouldBe(1);
        lru.TryGet("k", out int value).ShouldBeTrue();
        value.ShouldBe(49);
    }

    [Test]
    public void AReplaceLandingRightAfterAnAdd_IsNotOverwrittenByThatAdd()
    {
        // The race behind the `return` after a successful TryAdd in Set. Writer A adds the key and writer B
        // replaces it immediately afterwards. Without that return, A falls through to TryGetValue and
        // TryUpdate, reads B's entry, and writes its own value a second time: one Set takes effect twice, and
        // a reader can see A, then B, then A.
        //
        // Threads reach that window only by chance (docs/coverage.md, the BoundedLru.cs:167 entry). The key
        // places B's write there instead: the dictionary hashes the key on every call, and the key runs B's
        // write on its second hash. The mutant's fall-through TryGetValue is that second hash. The correct Set
        // makes no dictionary call after its add, so B runs from RunPendingRace once A has returned.
        //
        // Assumes TryAdd hashes the key once, true on every target today. A runtime that hashed twice would
        // run B inside A's add and fail this test on correct code with "A": a loud failure, never a false pass.
        BoundedLru<RacingKey, string> lru = new(4);
        RacingKey key = new();
        key.RaceAfterFirstHash = () => lru.Set(key, "B");

        lru.Set(key, "A");
        key.RunPendingRace();

        lru.TryGet(key, out string value).ShouldBeTrue();
        value.ShouldBe("B");
        lru.Count.ShouldBe(1);
    }

    /// <summary>
    /// A key that runs one action from inside the dictionary call that hashes it a second time.
    /// </summary>
    /// <remarks>
    /// Reference equality, and a constant hash, since only one instance is ever stored.
    /// </remarks>
    private sealed class RacingKey
    {
        private int _hashes;

        internal Action? RaceAfterFirstHash { get; set; }

        /// <summary>Runs the race now if no dictionary call has run it yet.</summary>
        internal void RunPendingRace() => TakeRace()?.Invoke();

        public override int GetHashCode()
        {
            if (++_hashes > 1)
            {
                TakeRace()?.Invoke();
            }

            return 17;
        }

        private Action? TakeRace()
        {
            Action? race = RaceAfterFirstHash;
            RaceAfterFirstHash = null;

            return race;
        }
    }
}
