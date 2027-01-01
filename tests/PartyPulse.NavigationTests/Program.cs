using PartyPulse.Services;
using PartyPulse.Windows;

namespace PartyPulse.NavigationTests;

internal static partial class Program
{
    private static readonly MainSubtabDefinition[] DjsSubtabs =
    [
        new(MainSubtab.DjsSettings, "Pricing"),
        new(MainSubtab.DjsDirectory, "Directory"),
    ];

    public static int Main()
    {
        var tests = new Action[]
        {
            TogglePageExpandsAndSelectsFirstSubtab,
            SecondToggleCollapsesWithoutChangingSelection,
            HiddenPreferredSubtabFallsBackAndRestores,
            NavigationStateIsVenueScoped,
            UnknownVisibilityIsHiddenUntilResolved,
            VisibilityIsRetainedWhileCapabilitiesReload,
            VisibilityCacheCanBeClearedForReauthentication,
            AccessLoadRunsOncePerAuthenticationSession,
            RefreshDeferralIsCappedAndResets,
            MiniTabCatalogMatchesRequestedOperations,
            MiniTabOrderAppendsMissingDefinitions,
            MiniTabMoveUsesPermittedNeighbors,
            TargetBlockedMiniTabRestoresAutomatically,
            SelectingAnotherMiniTabCancelsTargetRestore,
            PermissionLossFallsBackWithoutTargetPlaceholder,
            MiniTabRowsMatchCatalog,
            AccountantPrepayCoversOutstandingAndAddsSalaryOnce,
            AccountantPrepayRejectsInvalidAmounts,
            AccountantHistoryOrdersConfirmedBalanceChanges,
            AccountantPeakTracksStaffShortfallsBetweenClubPayments,
            AccountantDepositHistorySeparatesSalaryAndShortfall,
            PendingAccountantPaymentsAreAccountSpecific,
            OnlyPendingFinalizationsCanBecomeStale,
            AccountantPaymentCreationChecksTheLatestAccount,
            AccountantDropboxRequiresAnUnchangedPendingPayment,
            AccountantBalancesExplainWhoHoldsTheGil,
            WinnerAnnouncementsUsePlainDiscordNames,
            WinnerAnnouncementsSkipUnusableNames,
            WinnerAnnouncementsPreferNearbyLinkedCharacters,
            WinnerAnnouncementsUseTheVipDefaultWhenAway,
            WinnerAnnouncementsRequireOneVisibleVipMatch,
            DiscordChannelsAndRolesKeepLowercaseLettersOnly,
            GiftNavigationUsesIndependentGrants,
            GiftBundleRequiresValidContents,
            GiftBundleChecksStockByQuality,
            GiftRecipientsUseNameAndHomeWorld,
            GiftReceiptRequiresConfirmation,
            GiftTellUsesConfirmedRecipient,
            GiftExclusionIsReversible,
            GiftCanOnlyChangeBeforeDelivery,
            GiftRequestUsesLastAcknowledgedVersion,
            GiftResponseRestoresPendingTrade,
            GiftHistoryPreservesReceipts,
            GiftResponseRejectsInvalidSession,
            GiftResponseRejectsInvalidRecipients,
            GiftOpeningChoicesMergeAndOrderSessions,
            GiftOpeningRequiresLiveGreeterContext,
        };

        foreach (var test in tests)
        {
            test();
        }

        Console.WriteLine($"Passed {tests.Length} PartyPulse tests.");
        return 0;
    }

    private static void TogglePageExpandsAndSelectsFirstSubtab()
    {
        var state = new MainWindowNavigationState();
        var profileId = Guid.NewGuid();

        var selected = state.TogglePage(profileId, MainPage.Djs, DjsSubtabs);

        Equal(MainSubtab.DjsSettings, selected, nameof(TogglePageExpandsAndSelectsFirstSubtab));
        True(state.IsExpanded(profileId, MainPage.Djs), nameof(TogglePageExpandsAndSelectsFirstSubtab));
    }

    private static void SecondToggleCollapsesWithoutChangingSelection()
    {
        var state = new MainWindowNavigationState();
        var profileId = Guid.NewGuid();
        state.TogglePage(profileId, MainPage.Djs, DjsSubtabs);
        state.Select(profileId, MainPage.Djs, MainSubtab.DjsDirectory);

        var selected = state.TogglePage(profileId, MainPage.Djs, DjsSubtabs);

        Equal(MainSubtab.DjsDirectory, selected, nameof(SecondToggleCollapsesWithoutChangingSelection));
        False(state.IsExpanded(profileId, MainPage.Djs), nameof(SecondToggleCollapsesWithoutChangingSelection));
    }

    private static void HiddenPreferredSubtabFallsBackAndRestores()
    {
        var state = new MainWindowNavigationState();
        var profileId = Guid.NewGuid();
        state.Select(profileId, MainPage.Djs, MainSubtab.DjsDirectory);

        var fallback = state.Resolve(profileId, MainPage.Djs, [DjsSubtabs[0]]);
        var restored = state.Resolve(profileId, MainPage.Djs, DjsSubtabs);

        Equal(MainSubtab.DjsSettings, fallback.Id, nameof(HiddenPreferredSubtabFallsBackAndRestores));
        Equal(MainSubtab.DjsDirectory, restored.Id, nameof(HiddenPreferredSubtabFallsBackAndRestores));
    }

    private static void NavigationStateIsVenueScoped()
    {
        var state = new MainWindowNavigationState();
        var firstProfile = Guid.NewGuid();
        var secondProfile = Guid.NewGuid();
        state.Select(firstProfile, MainPage.Djs, MainSubtab.DjsDirectory);

        var first = state.Resolve(firstProfile, MainPage.Djs, DjsSubtabs);
        var second = state.Resolve(secondProfile, MainPage.Djs, DjsSubtabs);

        Equal(MainSubtab.DjsDirectory, first.Id, nameof(NavigationStateIsVenueScoped));
        Equal(MainSubtab.DjsSettings, second.Id, nameof(NavigationStateIsVenueScoped));
    }

    private static void VisibilityIsRetainedWhileCapabilitiesReload()
    {
        var state = new SubtabVisibilityState();
        var profileId = Guid.NewGuid();
        var hiddenKey = (profileId, MainSubtab.DjsPayments);
        var visibleKey = (profileId, MainSubtab.DjsDirectory);

        False(state.Resolve(hiddenKey, false), nameof(VisibilityIsRetainedWhileCapabilitiesReload));
        False(state.Resolve(hiddenKey, null), nameof(VisibilityIsRetainedWhileCapabilitiesReload));
        True(state.Resolve(hiddenKey, true), nameof(VisibilityIsRetainedWhileCapabilitiesReload));
        True(state.Resolve(visibleKey, true), nameof(VisibilityIsRetainedWhileCapabilitiesReload));
        True(state.Resolve(visibleKey, null), nameof(VisibilityIsRetainedWhileCapabilitiesReload));
    }

    private static void UnknownVisibilityIsHiddenUntilResolved()
    {
        var state = new SubtabVisibilityState();
        var key = (Guid.NewGuid(), MainSubtab.GiveawaysManage);

        False(state.Resolve(key, null), nameof(UnknownVisibilityIsHiddenUntilResolved));
        True(state.Resolve(key, true), nameof(UnknownVisibilityIsHiddenUntilResolved));
    }

    private static void VisibilityCacheCanBeClearedForReauthentication()
    {
        var state = new SubtabVisibilityState();
        var profileId = Guid.NewGuid();
        var key = (profileId, MainSubtab.DjsDirectory);
        True(state.Resolve(key, true), nameof(VisibilityCacheCanBeClearedForReauthentication));

        state.Clear(profileId);

        False(state.Resolve(key, null), nameof(VisibilityCacheCanBeClearedForReauthentication));
    }

    private static void AccessLoadRunsOncePerAuthenticationSession()
    {
        var state = new NavigationAccessLoadState();
        var profileId = Guid.NewGuid();
        var firstSession = new DateTimeOffset(2026, 8, 31, 11, 0, 0, TimeSpan.Zero);
        var secondSession = firstSession.AddMinutes(5);

        True(state.ShouldStart(profileId, firstSession), nameof(AccessLoadRunsOncePerAuthenticationSession));
        False(state.ShouldStart(profileId, firstSession), nameof(AccessLoadRunsOncePerAuthenticationSession));
        True(state.ShouldStartRemainder(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));
        False(state.ShouldStartRemainder(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));
        state.MarkResolved(profileId);
        True(state.IsResolved(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));
        True(state.ShouldStart(profileId, secondSession), nameof(AccessLoadRunsOncePerAuthenticationSession));
        False(state.HasStartedRemainder(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));
        True(state.IsResolved(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));

        state.Reset(profileId);

        False(state.IsResolved(profileId), nameof(AccessLoadRunsOncePerAuthenticationSession));
        True(state.ShouldStart(profileId, secondSession), nameof(AccessLoadRunsOncePerAuthenticationSession));
    }

    private static void RefreshDeferralIsCappedAndResets()
    {
        var state = new RefreshDeferralState();
        var startedAt = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);

        state.Observe(true, startedAt);
        True(state.ShouldDefer(startedAt.AddSeconds(59)), nameof(RefreshDeferralIsCappedAndResets));
        False(state.ShouldDefer(startedAt.AddMinutes(1)), nameof(RefreshDeferralIsCappedAndResets));

        state.Observe(false, startedAt.AddMinutes(2));
        state.Observe(true, startedAt.AddMinutes(3));
        True(state.ShouldDefer(startedAt.AddMinutes(3).AddSeconds(1)), nameof(RefreshDeferralIsCappedAndResets));
    }

    private static void MiniTabOrderAppendsMissingDefinitions()
    {
        var ordered = MiniTabCatalog.ResolveOrder(
            [MiniTabId.Vip.ToString(), "Unknown", MiniTabId.Dj.ToString(), MiniTabId.Vip.ToString()]);

        Equal(MiniTabId.Vip, ordered[0].Id, nameof(MiniTabOrderAppendsMissingDefinitions));
        Equal(MiniTabId.Dj, ordered[1].Id, nameof(MiniTabOrderAppendsMissingDefinitions));
        Equal(MiniTabCatalog.Features.Length, ordered.Count, nameof(MiniTabOrderAppendsMissingDefinitions));
        Equal(
            MiniTabCatalog.Features.Length,
            ordered.Select(static definition => definition.Id).Distinct().Count(),
            nameof(MiniTabOrderAppendsMissingDefinitions));
    }

    private static void MiniTabCatalogMatchesRequestedOperations()
    {
        AssertMini(MiniTabId.Dj, "DJ", MainPage.Djs, MainSubtab.DjsPayments, MiniTabCondition.LinkedDjTarget);
        AssertMini(MiniTabId.Greet, "Greet", MainPage.Greeter, MainSubtab.GreeterArrivals, MiniTabCondition.None);
        AssertMini(MiniTabId.Vip, "VIP", MainPage.Vip, MainSubtab.VipSales, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.VipArrivals, "VIP Arrivals", MainPage.Vip, MainSubtab.VipArrivalTracker, MiniTabCondition.None);
        AssertMini(MiniTabId.Photo, "Photo", MainPage.Photoshoots, MainSubtab.PhotoshootsSales, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.BarBuyout, "Bar Buyout", MainPage.Bar, MainSubtab.BarBuyouts, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.GambaShot, "Gamba Shot", MainPage.Bar, MainSubtab.BarGamba, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.Court, "Court", MainPage.Court, MainSubtab.CourtSales, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.PayCourt, "Pay Court", MainPage.Court, MainSubtab.CourtSettlements, MiniTabCondition.LinkedStaffTarget);
        AssertMini(MiniTabId.Accountant, "Accountant", MainPage.Court, MainSubtab.CourtAccountants, MiniTabCondition.CourtAccountantTarget);
        AssertMini(MiniTabId.OtherSales, "Other Sales", MainPage.OtherSales, MainSubtab.OtherSalesSell, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.OtherGames, "Other Games", MainPage.OtherGames, MainSubtab.OtherGamesSell, MiniTabCondition.AnyTarget);
        AssertMini(MiniTabId.NewPurchase, "New Purchase", MainPage.Purchases, MainSubtab.PurchasesCreate, MiniTabCondition.None);
        AssertMini(MiniTabId.PayStaff, "Pay Staff", MainPage.Staff, MainSubtab.StaffPayouts, MiniTabCondition.LinkedStaffTarget);
        AssertMini(MiniTabId.Settlements, "Settlements", MainPage.Finance, MainSubtab.FinanceSettlements, MiniTabCondition.PendingSettlement);
        AssertMini(MiniTabId.Macros, "Macros", MainPage.TimedMacros, MainSubtab.TimedMacrosRun, MiniTabCondition.None);
        AssertMini(MiniTabId.GiveawayWinners, "Winners", MainPage.Giveaways, MainSubtab.GiveawayWinners, MiniTabCondition.None);
        AssertMini(MiniTabId.Gifts, "Gifts", MainPage.Gifts, MainSubtab.GiftsGive, MiniTabCondition.None);
        Equal(18, MiniTabCatalog.Features.Length, nameof(MiniTabCatalogMatchesRequestedOperations));
    }

    private static void GiftNavigationUsesIndependentGrants()
    {
        const string test = nameof(GiftNavigationUsesIndependentGrants);
        var profile = Guid.NewGuid();
        var state = new MainWindowNavigationState();
        var mini = MiniTabCatalog.Features.Single(definition => definition.Page == MainPage.Gifts);
        var both = Visible(true, true);
        Equal(2, both.Length, test);
        Equal(new MainSubtabDefinition(MainSubtab.GiftsCreate, "Create"), both[0], test);
        Equal(new MainSubtabDefinition(MainSubtab.GiftsGive, "Give"), both[1], test);
        Equal(0, Visible(false, false).Length, test);
        Equal(MainSubtab.GiftsCreate, Visible(true, false).Single().Id, test);
        Equal(MainSubtab.GiftsGive, Visible(false, true).Single().Id, test);
        False(GiftNavigation.CanOpen(mini.Subtab, true, false), test);
        True(GiftNavigation.CanOpen(mini.Subtab, false, true), test);
        state.Select(profile, MainPage.Gifts, MainSubtab.GiftsGive);
        Equal(MainSubtab.GiftsCreate, state.Resolve(profile, MainPage.Gifts, Visible(true, false)).Id, test);
        Equal(MainSubtab.GiftsGive, state.Resolve(profile, MainPage.Gifts, both).Id, test);

        static MainSubtabDefinition[] Visible(bool create, bool give) =>
            GiftNavigation.Subtabs.Where(tab => GiftNavigation.CanOpen(tab.Id, create, give)).ToArray();
    }

    private static void MiniTabMoveUsesPermittedNeighbors()
    {
        var permitted = new HashSet<MiniTabId>
        {
            MiniTabId.Greet,
            MiniTabId.Photo,
        };

        var moved = MiniTabCatalog.Move([], MiniTabId.Photo, -1, permitted);
        var ordered = MiniTabCatalog.ResolveOrder(moved);
        var permittedOrder = ordered
            .Where(definition => permitted.Contains(definition.Id))
            .Select(static definition => definition.Id)
            .ToArray();

        Equal(MiniTabId.Photo, permittedOrder[0], nameof(MiniTabMoveUsesPermittedNeighbors));
        Equal(MiniTabId.Greet, permittedOrder[1], nameof(MiniTabMoveUsesPermittedNeighbors));
    }

    private static void TargetBlockedMiniTabRestoresAutomatically()
    {
        var state = new MiniWindowSelectionState();
        var configured = new HashSet<MiniTabId> { MiniTabId.Vip, MiniTabId.Greet };
        state.Select(MiniTabId.Vip);

        var blocked = state.Resolve(
            [MiniTabCatalog.Get(MiniTabId.Greet)],
            configured,
            new HashSet<MiniTabId> { MiniTabId.Vip });
        var restored = state.Resolve(
            [MiniTabCatalog.Get(MiniTabId.Vip), MiniTabCatalog.Get(MiniTabId.Greet)],
            configured,
            new HashSet<MiniTabId>());

        Equal(MiniTabId.Vip, blocked.SelectedTab, nameof(TargetBlockedMiniTabRestoresAutomatically));
        True(blocked.MissingTargetTab is not null, nameof(TargetBlockedMiniTabRestoresAutomatically));
        Equal(MiniTabId.Vip, blocked.MissingTargetTab!.Id, nameof(TargetBlockedMiniTabRestoresAutomatically));
        Equal(MiniTabId.Vip, restored.SelectedTab, nameof(TargetBlockedMiniTabRestoresAutomatically));
        True(restored.MissingTargetTab is null, nameof(TargetBlockedMiniTabRestoresAutomatically));
    }

    private static void SelectingAnotherMiniTabCancelsTargetRestore()
    {
        var state = new MiniWindowSelectionState();
        var configured = new HashSet<MiniTabId> { MiniTabId.Vip, MiniTabId.Greet };
        state.Select(MiniTabId.Vip);
        state.Resolve(
            [MiniTabCatalog.Get(MiniTabId.Greet)],
            configured,
            new HashSet<MiniTabId> { MiniTabId.Vip });

        state.Select(MiniTabId.Greet);
        var selected = state.Resolve(
            [MiniTabCatalog.Get(MiniTabId.Vip), MiniTabCatalog.Get(MiniTabId.Greet)],
            configured,
            new HashSet<MiniTabId>());

        Equal(MiniTabId.Greet, selected.SelectedTab, nameof(SelectingAnotherMiniTabCancelsTargetRestore));
    }

    private static void PermissionLossFallsBackWithoutTargetPlaceholder()
    {
        var state = new MiniWindowSelectionState();
        state.Select(MiniTabId.Vip);

        var selected = state.Resolve(
            [MiniTabCatalog.Get(MiniTabId.Greet)],
            new HashSet<MiniTabId> { MiniTabId.Greet },
            new HashSet<MiniTabId>());

        Equal(MiniTabId.Greet, selected.SelectedTab, nameof(PermissionLossFallsBackWithoutTargetPlaceholder));
        True(selected.MissingTargetTab is null, nameof(PermissionLossFallsBackWithoutTargetPlaceholder));
    }

    private static void MiniTabRowsMatchCatalog()
    {
        var tabCount = MiniTabCatalog.Features.Length + 1;
        Equal(3, MiniTabCatalog.GetRowCount(tabCount), nameof(MiniTabRowsMatchCatalog));
    }

    private static void WinnerAnnouncementsUsePlainDiscordNames()
    {
        const string test = nameof(WinnerAnnouncementsUsePlainDiscordNames);
        Equal("ChaosBun", DiscordNameFormatter.ForAnnouncement(@"@𝕮𝖍𝖆𝖔𝖘𝕭𝖚𝖓\~⛧", "Other", "user"), test);
        Equal("Luna O'Neil-42", DiscordNameFormatter.ForAnnouncement(" Lúna O'Neil-42 ", null, "user"), test);
        Equal("bun", DiscordNameFormatter.ForAnnouncement("ʙᴜɴ", null, "user"), test);
        Equal("say t", DiscordNameFormatter.ForAnnouncement("／say ＜t＞\r\n\u2028\u2029", null, "user"), test);
    }

    private static void WinnerAnnouncementsSkipUnusableNames()
    {
        const string test = nameof(WinnerAnnouncementsSkipUnusableNames);
        Equal("Mira", DiscordNameFormatter.ForAnnouncement("⛧", "Mira", "user"), test);
        Equal("star.bun_42", DiscordNameFormatter.ForAnnouncement(null, "._-", "star.bun_42"), test);
        True(DiscordNameFormatter.ForAnnouncement("⛧", " ", "___") is null, test);
    }

    private static void DiscordChannelsAndRolesKeepLowercaseLettersOnly()
    {
        const string test = nameof(DiscordChannelsAndRolesKeepLowercaseLettersOnly);
        Equal("chaosbun", DiscordNameFormatter.ForChannelOrRole("𝕮𝖍𝖆𝖔𝖘 ʙᴜɴ-42"), test);
        Equal("channel", DiscordNameFormatter.ForChannelOrRole("⛧"), test);
    }

    private static void AssertMini(
        MiniTabId id,
        string label,
        MainPage page,
        MainSubtab subtab,
        MiniTabCondition condition)
    {
        var definition = MiniTabCatalog.Get(id);
        Equal(label, definition.Label, nameof(MiniTabCatalogMatchesRequestedOperations));
        Equal(page, definition.Page, nameof(MiniTabCatalogMatchesRequestedOperations));
        Equal(subtab, definition.Subtab, nameof(MiniTabCatalogMatchesRequestedOperations));
        Equal(condition, definition.Condition, nameof(MiniTabCatalogMatchesRequestedOperations));
    }

    private static void Equal<T>(T expected, T actual, string testName)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{testName}: expected {expected}, received {actual}.");
        }
    }

    private static void True(bool value, string testName)
    {
        if (!value)
        {
            throw new InvalidOperationException($"{testName}: expected true.");
        }
    }

    private static void False(bool value, string testName) => True(!value, testName);
}
