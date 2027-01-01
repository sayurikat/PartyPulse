using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PartyPulse;
using PartyPulse.OpeningPublications;
using PartyPulse.PartyFinder;

internal sealed unsafe class Game : ICondition, IPlayerState, IGameGui, IPluginLog
{
    private struct Memory
    {
        public AgentLookingForGroup Agent;
        public AtkUnitBase Main, Detail, Conditions;
        public Button Button;
        public Node Node;
        public AtkEvent Event;
    }

    private readonly Memory* memory;
    private readonly OpeningPublicationManagementManager publications = new();
    private bool recruiting = true;
    private ConditionFlag? loading;

    public ref AgentLookingForGroup Agent => ref memory->Agent;
    public ref AtkUnitBase Main => ref memory->Main;
    public ref AtkUnitBase Detail => ref memory->Detail;
    public ref AtkUnitBase Conditions => ref memory->Conditions;
    public PartyFinderAutomationService Service { get; }
    public PartyFinderCoordinator Coordinator { get; } = new();
    public ulong ContentId { get; set; } = 7;
    public bool this[ConditionFlag flag] => flag == ConditionFlag.UsingPartyFinder ? recruiting : flag == loading;
    public void Warning(Exception error, string message, params object[] args) => throw new InvalidOperationException(message, error);

    public (nint Address, bool IsNull) GetAddonByName(string name, int index) => name switch
    {
        "LookingForGroup" => ((nint)(&memory->Main), false),
        "LookingForGroupDetail" => ((nint)(&memory->Detail), false),
        "LookingForGroupCondition" => ((nint)(&memory->Conditions), false),
        _ => (0, true),
    };

    public static void Run(string name, Action<Game> test, uint remaining = 60)
    {
        // Keep all fake client pointers stable for exactly one synchronous test.
        Memory data = default;
        try
        {
            test(new Game(&data, remaining));
            Console.WriteLine($"Passed {name}");
        }
        finally
        {
            AgentLookingForGroup.Current = null;
        }
    }

    private Game(Memory* data, uint remaining)
    {
        memory = data;
        AgentLookingForGroup.Current = &memory->Agent;
        memory->Node.Event = &memory->Event;
        memory->Button.AtkResNode = &memory->Node;
        Main = new() { ButtonId = 46, Button = &memory->Button };
        Detail = new() { ButtonId = 109, Button = &memory->Button, IsVisible = true };
        Conditions = new() { ButtonId = 113, Button = &memory->Button };

        var config = new Configuration();
        Service = new(config, publications, this, this, this, this) { Coordinator = Coordinator };
        Agent.ListingContentId = ContentId;
        Agent.LastViewedListing = (123, ContentId, remaining);
        Agent.StoredRecruitmentInfo.CommentString = publications.Publication.Text;
        Check(Service.Start(config.VenueConnections.Single(), publications.Publication, 60, out var error), error);
        Tick(0);
        Check(Service.State == PartyFinderAutomationState.WaitingForRefresh && Service.NextRefreshAt == At(remaining - 20),
            "Could not adopt the live listing.");
        Detail.IsVisible = false;
    }

    public static DateTimeOffset At(double seconds) => DateTimeOffset.UnixEpoch.AddSeconds(seconds);

    public void Tick(int seconds, bool active = true, ConditionFlag? zone = null)
    {
        publications.Now = At(seconds);
        recruiting = active;
        loading = zone;
        Service.Tick(publications.Now);
    }

    public void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException($"{message} At {publications.Now:T} in {Service.State}, {Service.StatusMessage}");
    }
}
