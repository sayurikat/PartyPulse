using Dalamud.Game.ClientState.Conditions;

// Only the members touched by PartyFinderAutomationService. No native client is loaded.
namespace Dalamud.Game.ClientState.Conditions
{
    public enum ConditionFlag { UsingPartyFinder, BetweenAreas, BetweenAreas51 }
}

namespace Dalamud.Plugin.Services
{
    public interface ICondition { bool this[ConditionFlag flag] { get; } }
    public interface IPlayerState { ulong ContentId { get; } }
    public interface IGameGui { (nint Address, bool IsNull) GetAddonByName(string name, int index); }
    public interface IPluginLog { void Warning(Exception error, string message, params object[] args); }
}

namespace FFXIVClientStructs.FFXIV.Client.UI.Agent
{
    public unsafe struct AgentLookingForGroup
    {
        public static AgentLookingForGroup* Current;
        public static AgentLookingForGroup* Instance() => Current;
        public RecruitmentInfo StoredRecruitmentInfo;
        public ulong ListingContentId;
        public (ulong ListingId, ulong LeaderContentId, uint TimeLeft) LastViewedListing;
        public int Opens, Shows;
        public void Show() => Shows++;
        public bool OpenListingByContentId(ulong id)
        {
            Opens++;
            return id == ListingContentId;
        }
    }

    public struct RecruitmentInfo
    {
        private static string comment = string.Empty;
        public string CommentString { get => comment; set => comment = value; }
    }
}

namespace FFXIVClientStructs.FFXIV.Component.GUI
{
    // Wire a single enabled button so clicks travel through the real TryClickButton.
    public unsafe struct AtkUnitBase
    {
        public bool IsVisible;
        public int Clicks;
        public uint ButtonId;
        public Button* Button;
        public Button* GetComponentButtonById(uint id) => id == ButtonId ? Button : null;
        public void ReceiveEvent(int type, int param, AtkEvent* pointer) => Clicks++;
        public void Close(bool force) => IsVisible = false;
    }

    public unsafe struct Button
    {
        public bool IsEnabled => true;
        public Node* AtkResNode;
        public Button AtkComponentBase => this;
        public Node* OwnerNode => AtkResNode;
    }

    public unsafe struct Node
    {
        public bool IsVisible() => true;
        public Node AtkResNode => this;
        public Node AtkEventManager => this;
        public AtkEvent* Event;
    }

    public struct AtkEvent
    {
        public AtkEvent State => this;
        public int EventType => 0;
        public int Param => 0;
    }
}
