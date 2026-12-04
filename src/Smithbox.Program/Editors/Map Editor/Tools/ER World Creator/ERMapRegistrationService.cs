using Andre.Formats;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.ParamEditor;
using StudioCore.Editors.TextEditor;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERMapRegistrationRequest
{
    public string MapId { get; set; } = "m31_08_00_00";
    public string DisplayName { get; set; } = "Custom Realm";
    public string GraceName { get; set; } = "Custom Realm Grace";
    public uint GraceAssetEntityId { get; set; }
    public uint GraceEventFlagId { get; set; }
    public int BonfireWarpRowId { get; set; }
    public int LocationTextId { get; set; }
    public int GraceTextId { get; set; }
    public Vector3 WorldPosition { get; set; } = Vector3.Zero;
    public int SubCategoryId { get; set; } = 1000;
    public ushort IconId { get; set; } = 20;
    public int? GparamRedirectMapId { get; set; }
    public bool RegisterWorldMapPoint { get; set; } = true;
    public bool RegisterLegacyConv { get; set; } = true;
    public bool SaveImmediately { get; set; } = true;

    public static ERMapRegistrationRequest FromMapId(
        string mapId,
        string displayName,
        string graceName,
        Vector3 worldPos)
    {
        var ids = ERWorldCreatorConstants.DeriveGraceEntityIds(mapId);
        return new ERMapRegistrationRequest
        {
            MapId = ERWorldCreatorConstants.NormalizeMapId(mapId),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? mapId : displayName.Trim(),
            GraceName = string.IsNullOrWhiteSpace(graceName) ? $"{mapId} Grace" : graceName.Trim(),
            GraceAssetEntityId = ids.AssetEntityId,
            GraceEventFlagId = ids.EventFlagId,
            BonfireWarpRowId = ids.BonfireWarpRowId,
            LocationTextId = ids.LocationTextId,
            GraceTextId = ids.LocationTextId + 1,
            WorldPosition = worldPos
        };
    }
}

public sealed class ERMapRegistrationResult
{
    public bool Success { get; set; }
    public List<string> UpdatedParams { get; } = new();
    public List<string> UpdatedFmgEntries { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Error { get; set; }
}

/// <summary>
/// Registers newly created Elden Ring maps and Sites of Grace in regulation.bin params
/// (MapDefaultInfoParam, BonfireWarpParam, WorldMapPointParam, WorldMapLegacyConvParam, GparamRefSettings)
/// and PlaceName FMGs inside item_dlc02.msgbnd.dcx (M1.3).
/// </summary>
public static class ERMapRegistrationService
{
    public static readonly int[] PlaceNameFmgIds = [19, 429];

    public static ERMapRegistrationResult RegisterParams(
        IReadOnlyDictionary<string, Param> paramsByName,
        ERMapRegistrationRequest req,
        Action<Param> onParamModified = null)
    {
        var result = new ERMapRegistrationResult();
        ArgumentNullException.ThrowIfNull(req);

        if (paramsByName == null || paramsByName.Count == 0)
        {
            result.Error = "No loaded ER params available.";
            return result;
        }

        if (!ERWorldCreatorConstants.TryParseMapId(req.MapId, out var aa, out var bb, out var cc, out _))
        {
            result.Error = $"Invalid ER map ID '{req.MapId}'.";
            return result;
        }

        int numericMapId = ERWorldCreatorConstants.ToNumericMapId(req.MapId);
        bool isOverworld = ERWorldCreatorConstants.IsOverworldMapId(req.MapId);

        // 1. MapDefaultInfoParam
        if (paramsByName.TryGetValue("MapDefaultInfoParam", out var mapDefaultParam))
        {
            var row = GetOrCreateClonedRow(mapDefaultParam, numericMapId, req.DisplayName, templateId: 10000000);
            SetCellIfExists(row, "disableParam_NT", (byte)0);
            SetCellIfExists(row, "EnableFastTravelEventFlagId", 0u);
            SetCellIfExists(row, "WeatherLotTimeOffsetIngameSeconds", 0);
            SetCellIfExists(row, "IsEnableBlendTimezoneEnvmap", (byte)1);
            SetCellIfExists(row, "MapLoHiChangeBorderDist_XZ", 40f);
            SetCellIfExists(row, "MapLoHiChangeBorderDist_Y", 40f);
            SetCellIfExists(row, "MapLoHiChangePlayDist", 5f);
            SetCellIfExists(row, "MapAutoDrawGroupBackFacePixelNum", 32400u);
            SetCellIfExists(row, "PlayerLigntScale", 1f); // Vanilla typo in MapDefaultInfoParam.xml
            SetCellIfExists(row, "IsEnableTimezonnePlayerLigntScale", (byte)1); // Vanilla typo in MapDefaultInfoParam.xml
            onParamModified?.Invoke(mapDefaultParam);
            result.UpdatedParams.Add($"MapDefaultInfoParam[{numericMapId}]");
        }
        else
        {
            result.Warnings.Add("MapDefaultInfoParam not found in regulation.");
        }

        // 2. BonfireWarpParam (Site of Grace fast-travel registration)
        if (paramsByName.TryGetValue("BonfireWarpParam", out var bonfireParam))
        {
            var row = GetOrCreateClonedRow(bonfireParam, req.BonfireWarpRowId, req.GraceName, templateId: 100000);
            SetCellIfExists(row, "disableParam_NT", (byte)0);
            SetCellIfExists(row, "eventflagId", req.GraceEventFlagId);
            SetCellIfExists(row, "bonfireEntityId", req.GraceAssetEntityId);
            SetCellIfExists(row, "bonfireSubCategoryId", req.SubCategoryId);
            SetCellIfExists(row, "bonfireSubCategorySortId", (ushort)100);
            SetCellIfExists(row, "dispMinZoomStep", (byte)0);
            SetCellIfExists(row, "selectMinZoomStep", (byte)0);
            SetCellIfExists(row, "iconId", req.IconId);
            SetCellIfExists(row, "dispMask00", (byte)1);
            SetCellIfExists(row, "dispMask01", (byte)0);
            SetCellIfExists(row, "dispMask02", (byte)0);
            SetCellIfExists(row, "areaNo", aa);
            SetCellIfExists(row, "gridXNo", bb);
            SetCellIfExists(row, "gridZNo", cc);
            SetCellIfExists(row, "posX", req.WorldPosition.X);
            SetCellIfExists(row, "posY", req.WorldPosition.Y);
            SetCellIfExists(row, "posZ", req.WorldPosition.Z);
            SetCellIfExists(row, "textId1", req.GraceTextId);
            SetCellIfExists(row, "textType1", (byte)0);
            onParamModified?.Invoke(bonfireParam);
            result.UpdatedParams.Add($"BonfireWarpParam[{req.BonfireWarpRowId}]");
        }
        else
        {
            result.Warnings.Add("BonfireWarpParam not found in regulation.");
        }

        // 3. WorldMapPointParam
        if (req.RegisterWorldMapPoint && paramsByName.TryGetValue("WorldMapPointParam", out var worldPointParam))
        {
            var row = GetOrCreateClonedRow(worldPointParam, req.BonfireWarpRowId, req.DisplayName, templateId: 100000);
            SetCellIfExists(row, "disableParam_NT", (byte)0);
            SetCellIfExists(row, "eventFlagId", req.GraceEventFlagId);
            SetCellIfExists(row, "iconId", req.IconId);
            SetCellIfExists(row, "dispMask00", (byte)1);
            SetCellIfExists(row, "areaNo", aa);
            SetCellIfExists(row, "gridXNo", bb);
            SetCellIfExists(row, "gridZNo", cc);
            SetCellIfExists(row, "posX", req.WorldPosition.X);
            SetCellIfExists(row, "posY", req.WorldPosition.Y);
            SetCellIfExists(row, "posZ", req.WorldPosition.Z);
            SetCellIfExists(row, "textId1", req.LocationTextId);
            SetCellIfExists(row, "dispMinZoomStep", (byte)0);
            SetCellIfExists(row, "selectMinZoomStep", (byte)0);
            onParamModified?.Invoke(worldPointParam);
            result.UpdatedParams.Add($"WorldMapPointParam[{req.BonfireWarpRowId}]");
        }

        // 4. WorldMapLegacyConvParam (maps legacy dungeon coordinates to world map overworld coordinates)
        if (req.RegisterLegacyConv && !isOverworld && paramsByName.TryGetValue("WorldMapLegacyConvParam", out var legacyConvParam))
        {
            int convId = numericMapId / 100;
            var row = GetOrCreateClonedRow(legacyConvParam, convId, req.DisplayName, templateId: 100000);
            SetCellIfExists(row, "disableParam_NT", (byte)0);
            SetCellIfExists(row, "srcAreaNo", aa);
            SetCellIfExists(row, "srcGridXNo", bb);
            SetCellIfExists(row, "srcGridZNo", cc);
            SetCellIfExists(row, "srcPosX", req.WorldPosition.X);
            SetCellIfExists(row, "srcPosY", req.WorldPosition.Y);
            SetCellIfExists(row, "srcPosZ", req.WorldPosition.Z);
            SetCellIfExists(row, "dstAreaNo", (byte)60);
            SetCellIfExists(row, "dstGridXNo", (byte)42);
            SetCellIfExists(row, "dstGridZNo", (byte)36);
            SetCellIfExists(row, "dstPosX", 0f);
            SetCellIfExists(row, "dstPosY", 0f);
            SetCellIfExists(row, "dstPosZ", 0f);
            SetCellIfExists(row, "isBasePoint", (byte)1);
            onParamModified?.Invoke(legacyConvParam);
            result.UpdatedParams.Add($"WorldMapLegacyConvParam[{convId}]");
        }

        // 5. Optional GparamRefSettings redirect
        if (req.GparamRedirectMapId.HasValue && paramsByName.TryGetValue("GparamRefSettings", out var gparamRefParam))
        {
            var row = GetOrCreateClonedRow(gparamRefParam, numericMapId, req.DisplayName, templateId: 10000000);
            SetCellIfExists(row, "disableParam_NT", (byte)0);
            SetCellIfExists(row, "RefTargetMapId", req.GparamRedirectMapId.Value);
            onParamModified?.Invoke(gparamRefParam);
            result.UpdatedParams.Add($"GparamRefSettings[{numericMapId}]");
        }

        result.Success = true;
        return result;
    }

    public static void UpsertPlaceNameInFmg(FMG fmg, int textId, string text)
    {
        ArgumentNullException.ThrowIfNull(fmg);

        var existing = fmg.Entries.FirstOrDefault(e => e.ID == textId);
        if (existing != null)
        {
            existing.Text = text;
            return;
        }

        fmg.Entries.Add(new FMG.Entry(fmg, textId, text));
        fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
    }

    public static byte[] UpdatePlaceNameBinder(byte[] msgBndBytes, IReadOnlyList<(int Id, string Text)> entries)
    {
        ArgumentNullException.ThrowIfNull(msgBndBytes);
        ArgumentNullException.ThrowIfNull(entries);

        using var bnd = BND4.Read(msgBndBytes);
        int updatedFmgs = 0;

        foreach (var file in bnd.Files)
        {
            if (!PlaceNameFmgIds.Contains(file.ID) &&
                !file.Name.Contains("PlaceName", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fmg = FMG.Read(file.Bytes);
            foreach (var (id, text) in entries)
                UpsertPlaceNameInFmg(fmg, id, text);

            file.Bytes = fmg.Write();
            updatedFmgs++;
        }

        if (updatedFmgs == 0)
            throw new InvalidDataException("No PlaceName FMG (ID 19 / 429) was found inside msgbnd.");

        return bnd.Write();
    }

    public static ERMapRegistrationResult RegisterInProject(ProjectEntry project, ERMapRegistrationRequest req)
    {
        var result = new ERMapRegistrationResult();
        if (project?.Handler == null)
        {
            result.Error = "No active project handler.";
            return result;
        }

        try
        {
            // 1. Update regulation.bin params via ParamBank
            var paramBank = project.Handler.ParamData?.PrimaryBank;
            if (paramBank?.Params != null && paramBank.Params.Count > 0)
            {
                var paramRes = RegisterParams(paramBank.Params, req, ParamDirtyTracker.MarkDirty);
                result.UpdatedParams.AddRange(paramRes.UpdatedParams);
                result.Warnings.AddRange(paramRes.Warnings);
                if (!paramRes.Success)
                {
                    result.Error = paramRes.Error;
                    return result;
                }

                if (req.SaveImmediately)
                {
                    var savedParams = paramBank.Save().GetAwaiter().GetResult();
                    if (!savedParams)
                        result.Warnings.Add("ParamBank.Save() returned false; verify regulation.bin write permissions.");
                }
            }
            else
            {
                result.Warnings.Add("ParamData.PrimaryBank is not loaded yet; open Param Editor or load params to write regulation.bin.");
            }

            // 2. Update PlaceName FMGs in item_dlc02.msgbnd.dcx via TextBank
            var textBank = project.Handler.TextData?.PrimaryBank;
            if (textBank?.Containers != null && textBank.Containers.Count > 0)
            {
                var itemDlc02 = textBank.Containers
                    .FirstOrDefault(kv => kv.Key.Filename.Equals("item_dlc02", StringComparison.OrdinalIgnoreCase))
                    .Value;

                if (itemDlc02 == null)
                {
                    itemDlc02 = textBank.Containers
                        .FirstOrDefault(kv => kv.Key.Filename.StartsWith("item", StringComparison.OrdinalIgnoreCase))
                        .Value;
                }

                if (itemDlc02 != null)
                {
                    if (itemDlc02.FmgWrappers == null || itemDlc02.FmgWrappers.Count == 0)
                        textBank.LoadFmgWrappers(itemDlc02);

                    var placeNameFmgs = itemDlc02.FmgWrappers?
                        .Where(w => PlaceNameFmgIds.Contains(w.ID) ||
                                    (w.Name?.Contains("PlaceName", StringComparison.OrdinalIgnoreCase) ?? false))
                        .ToList();

                    if (placeNameFmgs != null && placeNameFmgs.Count > 0)
                    {
                        foreach (var wrapper in placeNameFmgs)
                        {
                            UpsertPlaceNameInFmg(wrapper.File, req.LocationTextId, req.DisplayName);
                            UpsertPlaceNameInFmg(wrapper.File, req.GraceTextId, req.GraceName);
                            wrapper.IsDirty = true;
                            result.UpdatedFmgEntries.Add($"{itemDlc02.FileEntry.Filename}[{wrapper.ID}] -> {req.LocationTextId}/{req.GraceTextId}");
                        }

                        TextFinder.InvalidateCache();

                        if (req.SaveImmediately)
                            textBank.SaveTextFiles();
                    }
                    else
                    {
                        result.Warnings.Add($"No PlaceName FMG wrapper found inside {itemDlc02.FileEntry.Filename}.");
                    }
                }
                else
                {
                    result.Warnings.Add("item_dlc02.msgbnd.dcx container not found in TextBank.");
                }
            }
            else
            {
                result.Warnings.Add("TextData.PrimaryBank is not loaded yet; PlaceName FMGs were skipped.");
            }

            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"ER Map registration failed: {ex.Message}";
            Smithbox.LogError(typeof(ERMapRegistrationService), result.Error, ex);
            return result;
        }
    }

    private static Param.Row GetOrCreateClonedRow(Param param, int rowId, string name, int templateId)
    {
        var existing = param.Rows.FirstOrDefault(r => r.ID == rowId);
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(name))
                existing.Name = name;
            return existing;
        }

        var template = param.Rows.FirstOrDefault(r => r.ID == templateId) ?? param.Rows.FirstOrDefault();
        Param.Row created = template != null
            ? new Param.Row(template) { ID = rowId, Name = name }
            : new Param.Row(rowId, name, param);

        param.AddRow(created);
        return created;
    }

    private static void SetCellIfExists(Param.Row row, string fieldName, object value)
    {
        var cell = row[fieldName];
        if (cell == null)
            return;

        var cellValue = cell.Value;
        var current = cellValue.Value;
        if (current != null)
        {
            var targetType = current.GetType();
            if (value != null && value.GetType() != targetType)
                value = Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }

        cellValue.SetValue(value);
    }
}
