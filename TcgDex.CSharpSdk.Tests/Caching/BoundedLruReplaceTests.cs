namespace TcgDex.Tests.Caching;

using TcgDex.Caching;

/// <summary>
/// Storing a key that another write or removal touches between the steps of
/// <c>Set</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>There is no threaded test here.</b> The race behind the retry loop in
/// <c>Set</c> (a removal landing between a failed <c>TryAdd</c> and the write
/// after it; the comment in <c>Set</c> owns the account) once had a threaded
/// test. The manipulation harness reported it INSENSITIVE: with the defect
/// reintroduced it stayed green, because the window is a few instructions wide
/// and <c>Evict</c> then re-derived the counter, erasing the evidence. It was
/// deleted, since an insensitive test reads as evidence. <c>Evict</c> no longer
/// re-derives the counter, and that measurement has not been repeated since.
/// </para>
/// <para>
/// The interleaving tested here is driven without threads, by a key whose hash
/// runs the second writer (<see cref="RacingKey"/>).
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
        // Kills the mutant that removes the `return` after a successful TryAdd in Set. Why that mutant is not
        // equivalent is in docs/coverage.md (search for this test's name).
        //
        // Writer A adds the key, writer B replaces it straight after. The dictionary hashes the key on every
        // call, and the key runs B's write on its second hash. With the mutant, that second hash is A's
        // fall-through TryGetValue, so B lands inside A's Set and A then writes over it: "A". Below the bound
        // the correct Set makes no dictionary call after its add, so B runs from RunPendingRace once A has
        // returned: "B".
        //
        // Assumes TryAdd hashes the key exactly once and TryGetValue hashes it, as both do on every target
        // today. An extra dictionary call added to Set after the add would run B there and fail this test on
        // correct code.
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
