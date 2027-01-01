#if PARTYPULSE_RUNTIME_STATUS
using System;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PartyPulse.Models;
using PartyPulse.Services;

namespace PartyPulse.Windows;

internal sealed class RuntimeDiagnosticsWindow : Window
{
    private static readonly JsonSerializerOptions SnapshotJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly RuntimeGameChecks gameChecks;
    private readonly VenueLocationProvider locationProvider;
    private string? snapshot;
    private bool snapshotFailed;
    private bool refreshRequested;

    public RuntimeDiagnosticsWindow(RuntimeGameChecks gameChecks, VenueLocationProvider locationProvider)
        : base("PartyPulse Runtime Diagnostics")
    {
        this.gameChecks = gameChecks;
        this.locationProvider = locationProvider;
        Size = new Vector2(580, 540);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Open()
    {
        IsOpen = true;
        refreshRequested = true;
    }

    public override void OnClose()
    {
        snapshot = null;
        snapshotFailed = false;
    }

    public void UpdateSnapshot()
    {
        if (!IsOpen)
            return;

        if (!Plugin.ClientState.IsLoggedIn)
        {
            snapshot = null;
            refreshRequested = true;
            return;
        }

        if (!refreshRequested)
            return;

        refreshRequested = false;
        VenueAddress? address;
        try
        {
            locationProvider.TryGetCurrentHousingAddress(out address, out _);
        }
        catch (Exception)
        {
            address = null;
        }

        try
        {
            snapshot = JsonSerializer.Serialize(gameChecks.Read(address), SnapshotJson);
            snapshotFailed = false;
        }
        catch (Exception)
        {
            snapshot = null;
            snapshotFailed = true;
        }
    }

    public override void Draw()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            ImGui.TextUnformatted("Log in to read PartyPulse diagnostics.");
            return;
        }

        if (ImGui.Button("Refresh"))
            refreshRequested = true;

        if (snapshot is not { } json)
        {
            ImGui.TextUnformatted(snapshotFailed ? "The diagnostics read failed. Try Refresh again." : "Reading diagnostics...");
            return;
        }

        ImGui.SameLine();
        if (ImGui.Button("Copy JSON"))
            ImGui.SetClipboardText(json);

        if (ImGui.BeginChild("RuntimeSnapshot", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar))
            ImGui.TextUnformatted(json);
        ImGui.EndChild();
    }
}
#endif
