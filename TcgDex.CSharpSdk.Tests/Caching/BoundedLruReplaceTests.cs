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
/// memory. Checked against the code, it does not: <c>Evict</c> re-derives the
/// counter from the dictionary rather than decrementing it, so every eviction
/// wipes whatever drift has built up. The store can sit over its bound by the
/// drift accumulated since the last eviction, and then corrects itself.
/// </para>
/// <para>
/// A concurrency test was written for it and deleted after the manipulation
/// harness reported it INSENSITIVE: reintroducing the defect left it green. The
/// effect is below the resolution of anything observable from outside — each
/// occurrence costs one entry, the window is a few instructions wide, and
/// eviction erases the evidence. An insensitive test is worse than no test,
/// because it reads as evidence.
/// </para>
/// <para>
/// The fix is kept regardless. It costs one retry loop, removes a real
/// inconsistency between the counter and the store, and has no downside — but it
/// is a tidiness fix, not the memory leak it was reported as.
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
        // replaces it immediately afterwards, so B is the later write and its value must be the one stored.
        // Without that return, A falls through to TryGetValue and TryUpdate, reads B's entry, and overwrites
        // it with its own: a lost update.
        //
        // Threads hit that window only by luck: the scheduled mutation runs killed the mutant in 2 of 12
        // nights, both by timeout. The key makes it deterministic instead. The dictionary hashes the key on
        // every call, so B's write runs inside the first dictionary call A makes AFTER its add. The correct
        // Set makes no such call, so B runs once A has returned instead: the same order of events, A's add
        // then B's replace, reached without a race.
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
