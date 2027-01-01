using static Dalamud.Game.ClientState.Conditions.ConditionFlag;
using static PartyPulse.PartyFinder.PartyFinderAutomationState;
using static Game;

// Unless overridden the adopted listing expires at +60 and renewal is due at +40.
Run("temporary flag loss restores the unchanged renewal time", game =>
{
    var original = game.Service.StatusMessage;
    game.Tick(2, false);
    game.Check(game.Service.IsRunning && game.Service.StatusMessage != original, "Missing interruption warning.");
    game.Tick(3);
    game.Check(game.Service.StatusMessage.Contains("Expiry renewal") && game.Service.NextRefreshAt == At(40),
        "The warning hid the original timer.");
    game.Tick(40);
    game.Check(game.Agent.Opens == 1, "The recovered timer did not fire.");
});

Run("a blank comment and a zone change both restore the spacing timer", game =>
{
    game.Coordinator.Plan = new(At(40), At(1200));
    game.Tick(1);
    var spacing = game.Service.StatusMessage;
    game.Agent.StoredRecruitmentInfo.CommentString = "";
    game.Tick(2);
    game.Check(game.Service.StatusMessage != spacing, "Missing loading message.");
    game.Tick(3, zone: BetweenAreas);
    game.Agent.StoredRecruitmentInfo.CommentString = "Party";
    game.Tick(4);
    game.Check(game.Service.StatusMessage == spacing && game.Service.NextRefreshAt == At(40), "Lost the spacing timer.");
}, remaining: 1200);

foreach (var flag in new[] { BetweenAreas, BetweenAreas51 })
{
    Run($"{flag} blocks opening and catches up on return", game =>
    {
        game.Tick(37, zone: flag);
        game.Tick(44, zone: flag);
        game.Check(game.Agent.Opens == 0 && game.Service.NextRefreshAt == At(40), "Opened or rescheduled during loading.");
        game.Tick(45);
        game.Check(game.Agent.Opens == 1 && game.Service.State == WaitingForDetail, "Missed overdue renewal.");
    });

    Run($"{flag} blocks submission even with visible conditions", game =>
    {
        PrepareSubmit(game);
        game.Tick(42, zone: flag);
        game.Tick(50, zone: flag);
        game.Check(game.Conditions.Clicks == 0 && game.Service.IsRunning, "Submitted or timed out while loading.");
        game.Tick(51);
        game.Check(game.Conditions.Clicks == 1 && game.Service.State == VerifyingRefresh, "Did not resume submission.");
    });
}

foreach (var delay in new[] { 5, 20, 21 })
{
    Run($"spacing plan rechecked when {delay} seconds late", game =>
    {
        game.Coordinator.Plan = new(At(40), At(1200));
        game.Tick(5);
        game.Check(game.Service.NextRefreshAt == At(40), "Spacing was not scheduled.");
        game.Tick(37, zone: BetweenAreas);
        game.Tick(40 + delay);
        if (delay <= 20)
            game.Check(game.Agent.Opens == 1 && game.Service.State == WaitingForDetail, "Missed a valid spacing repost.");
        else
            game.Check(game.Service.NextRefreshAt == At(1180) && game.Agent.Opens == 0, "An obsolete repost was attempted.");
    }, remaining: 1200);
}

Run("an obsolete spacing plan cannot submit from a surviving window", game =>
{
    game.Coordinator.Plan = new(At(40), At(1200));
    PrepareSubmit(game);
    game.Tick(42, zone: BetweenAreas51);
    game.Tick(65);
    game.Tick(66);
    game.Check(game.Conditions.Clicks == 0 && game.Service.NextRefreshAt == At(1180) &&
               game.Service.StatusMessage.Contains("Expiry renewal"), "Stale spacing plan or message survived.");
}, remaining: 1200);

Run("travel closing an unsubmitted window reopens from the current schedule", game =>
{
    PrepareSubmit(game);
    game.Tick(42, zone: BetweenAreas);
    game.Detail.IsVisible = game.Conditions.IsVisible = false;
    game.Tick(52);
    game.Check(game.Service.State == WaitingForDetail && game.Agent.Opens == 2 && game.Conditions.Clicks == 0,
        "Retried a closed window instead of rechecking the listing.");
});

Run("expiry recovery survives the retry delay after a failed open", game =>
{
    game.Agent.ListingContentId = 0;
    game.Tick(57);
    game.Tick(58);
    game.Tick(60, false);
    game.Tick(63, false);
    game.Check(game.Agent.Opens == 1 && game.Agent.Shows == 1, "Forgot the expiry attempt during backoff.");
});

Run("a stale window cannot submit or block recovery of an expired listing", game =>
{
    PrepareSubmit(game);
    game.Tick(42, false, BetweenAreas);
    game.Agent.StoredRecruitmentInfo.CommentString = "";
    game.Tick(64, false);
    game.Tick(67, false);
    game.Check(game.Conditions.Clicks == 0 && game.Agent.Shows == 0, "Reposted over visible conditions.");
    game.Detail.IsVisible = game.Conditions.IsVisible = false;
    game.Tick(68, false);
    game.Check(game.Agent.Shows == 1, "Expired listing was stranded by stale UI.");
});

Run("a listing removed while opening its detail stays removed across travel", game =>
{
    game.Tick(40);
    game.Tick(41, false);
    game.Tick(42, false, BetweenAreas);
    game.Tick(64, false);
    game.Tick(67, false);
    game.Tick(132, false);
    game.Check(game.Agent.Shows == 0 && !game.Service.IsRunning, "Revived a listing removed before travel.");
});

Run("a changed listing is left alone when travel ends", game =>
{
    game.Tick(37, zone: BetweenAreas51);
    game.Agent.StoredRecruitmentInfo.CommentString = "Another listing";
    game.Tick(64);
    game.Check(!game.Service.IsRunning && game.Agent.Shows == 0 && game.Agent.Opens == 0 &&
               game.Agent.StoredRecruitmentInfo.CommentString == "Another listing", "Overwrote a changed listing.");
});

Run("a witnessed transition spanning expiry allows one repost after stable absence", game =>
{
    game.Tick(37, false, BetweenAreas);
    game.Tick(62, false, BetweenAreas);
    game.Agent.StoredRecruitmentInfo.CommentString = "";
    game.Tick(64, false);
    game.Tick(65, false);
    game.Check(game.Agent.Shows == 0, "Reposted without waiting for the game state to settle.");
    game.Tick(69, false);
    game.Check(game.Agent.Shows == 1 && game.Service.State == WaitingForInitialWindow, "Expired listing not recovered.");
    game.Main.IsVisible = true;
    game.Tick(70, false);
    game.Conditions.IsVisible = true;
    game.Tick(71, false);
    game.Tick(72);
    game.Tick(73);
    game.Check(game.Agent.Shows == 1 && game.Conditions.Clicks == 1 && game.Service.NextRefreshAt == At(72 + 3580),
        "Expected one replacement with a new expiry timer.");
});

foreach (var preexistingLoss in new[] { true, false })
{
    Run(preexistingLoss ? "absence before loading cannot arm a repost" : "absence alone cannot arm a repost", game =>
    {
        if (preexistingLoss)
        {
            game.Tick(35, false);
            game.Tick(37, false, BetweenAreas);
        }
        game.Tick(64, false);
        game.Tick(69, false);
        game.Tick(155, false);
        game.Check(game.Agent.Shows == 0 && !game.Service.IsRunning, "A missing listing should have stopped.");
    });
}

Run("post-submit loading requires a fresh read, never a second submit", game =>
{
    PrepareSubmit(game);
    game.Tick(42);
    game.Check(game.Service.State == VerifyingRefresh && game.Conditions.Clicks == 1, "Renewal was not submitted.");
    game.Conditions.IsVisible = false;
    game.Detail.IsVisible = false;
    game.Tick(43, false, BetweenAreas51);
    game.Tick(57, false, BetweenAreas51);
    game.Tick(87, false, BetweenAreas51);
    game.Tick(88);
    game.Check(game.Agent.Opens == 2 && game.Service.State == VerifyingRefresh, "Missing fresh read after loading.");
    game.Detail.IsVisible = true;
    game.Agent.LastViewedListing.TimeLeft = 3553; // Same ID, 47 seconds since submission.
    game.Tick(89);
    game.Check(game.Service.NextRefreshAt == At(42 + 3580) && game.Coordinator.Events.SequenceEqual(["started", "renewed"]),
        "Did not confirm the aged timer.");
    game.Check(game.Conditions.Clicks == 1 && game.Agent.Shows == 0, "Duplicated the renewal.");
});

Run("a spacing renewal can be confirmed after a load longer than the timer gain", game =>
{
    game.Coordinator.Plan = new(At(40), At(3600));
    PrepareSubmit(game, 3559);
    game.Tick(42);
    game.Conditions.IsVisible = game.Detail.IsVisible = false;
    game.Tick(43, zone: BetweenAreas);
    game.Tick(100);
    game.Detail.IsVisible = true;
    game.Agent.LastViewedListing.TimeLeft = 3541;
    game.Tick(101);
    game.Check(game.Conditions.Clicks == 1 && game.Service.NextRefreshAt == At(42 + 3580),
        "Missed the new expiry because the displayed timer decreased.");
}, remaining: 3600);

Run("a cached timer cannot confirm a renewal after loading", game =>
{
    PrepareSubmit(game);
    game.Tick(42);
    game.Conditions.IsVisible = false;
    game.Tick(43, zone: BetweenAreas);
    game.Tick(88);
    game.Detail.IsVisible = true; // Reopened detail still shows the original 19 seconds.
    game.Tick(89);
    game.Tick(99);
    game.Tick(110);
    game.Check(!game.Service.IsRunning && !game.Coordinator.Events.Contains("renewed"), "Accepted stale timer.");
    game.Check(game.Conditions.Clicks == 1 && game.Agent.Shows == 0, "Retried the submit during verification.");
});

foreach (var stop in new[] { true, false })
{
    Run(stop ? "manual stop survives loading" : "character change cancels pending recovery", game =>
    {
        game.Tick(37, zone: BetweenAreas);
        if (stop)
            game.Service.Stop();
        else
            game.ContentId++;
        game.Tick(64, false);
        game.Tick(69, false);
        game.Tick(70);
        game.Check(!game.Service.IsRunning && game.Agent.Opens == 0 && game.Agent.Shows == 0, "Revived a cancelled session.");
    });
}

static void PrepareSubmit(Game game, uint remaining = 19)
{
    game.Tick(40);
    game.Detail.IsVisible = true;
    game.Agent.LastViewedListing.TimeLeft = remaining;
    game.Tick(41);
    game.Check(game.Detail.Clicks == 1 && game.Service.State == WaitingForConditions, "Failed to open conditions.");
    game.Conditions.IsVisible = true;
}
