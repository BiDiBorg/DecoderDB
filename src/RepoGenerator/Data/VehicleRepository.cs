using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using org.bidib.Net.Core.Services.Interfaces;
using org.bidib.Net.DecoderDB.Models.Vehicle;

namespace org.bidib.DecocderDB.RepoGenerator.Data;

public class VehicleRepository(
    IIoService ioService,
    IJsonService jsonService,
    ILogger<VehicleRepository> logger) : IVehicleRepository
{
    private readonly Dictionary<VehicleDefinition, FileInfo> vehicles = new();

    public ICollection<VehicleDefinition> Vehicles => vehicles.Keys;

    public void Reload(string configRepoPath)
    {
        vehicles.Clear();
        LoadVehicles(configRepoPath);
    }

    private void LoadVehicles(string repoPath)
    {
        var firmwarePath = ioService.GetPath(repoPath, "vehicles");

        if (!ioService.DirectoryExists(firmwarePath))
        {
            logger.LogWarning("Directory {Path} does not exist", firmwarePath);
            return;
        }

        var files = new List<string>();

        var directories = ioService.GetDirectories(firmwarePath);
        logger.LogInformation("{Directories} directories found", directories.Length);

        foreach (var manufacturerDirectory in directories)
        {
            var jsonFiles = ioService.GetFiles(manufacturerDirectory, "*.json");
            files.AddRange(jsonFiles);
            logger.LogInformation("{Files} files found in {Directory}", jsonFiles.Length, manufacturerDirectory);
        }

        logger.LogInformation("{Files} total files", files.Count);
        foreach (var file in files)
        {
            LoadFromFile(file);
        }

        logger.LogInformation("{Files} vehicles loaded", vehicles.Count);
    }

    private void LoadFromFile(string file)
    {
        logger.LogInformation("Processing {File}", file);
        var vehicle = jsonService.LoadFromFile<VehicleDefinition>(file);

        if (vehicle == null)
        {
            logger.LogWarning("Vehicle could not be parsed! Skipping ...");
            return;
        }

        ValidateVehicle(vehicle, vehicle.Id, file);

        vehicle.SourceFile = ioService.GetFileName(file);
        vehicles.Add(vehicle, new FileInfo(file));
    }

    private static void ValidateVehicle(VehicleDefinition vehicle, string id, string file)
    {
        string[] types = ["loco", "loco-sound", "car", "car-sound", "function", "function-sound", "susi", "susi-sound"];
        string[] gauges = ["H0", "TT", "N"];
        if (vehicle == null || vehicle.Id != id || string.IsNullOrWhiteSpace(vehicle.Name) ||
            !Enumerable.Contains(types, vehicle.Type) || !Enumerable.Contains(gauges, vehicle.Gauge) ||
            vehicle.Length < 0 || vehicle.Width < 0 || vehicle.Height < 0 ||
            vehicle.Images.Any(string.IsNullOrWhiteSpace) ||
            vehicle.Images.Distinct(StringComparer.Ordinal).Count() != vehicle.Images.Length ||
            vehicle.LookupKey?.Any(cv => cv == null || cv.Cv is < 1 or > 1024 || cv.Value is < 0 or > 255) == true ||
            vehicle.Functions.Any(f => f == null || f.Index is < 0 or > 28 ||
                                       f.Descriptions.Length == 0 || f.Descriptions.Any(d =>
                                           d == null || string.IsNullOrWhiteSpace(d.Language)) ||
                                       !ValidIcon(f.Icon) || !ValidIcon(f.IconActive)))
        {
            throw new InvalidDataException(
                $"Invalid vehicle definition '{file}': check id, metadata, images, lookupKey and functions.");
        }
    }

    private static bool ValidIcon(string icon) => icon == null ||
                                                  (icon.StartsWith("lib:", StringComparison.Ordinal) &&
                                                   icon.Length > 4) ||
                                                  (icon.StartsWith("custom:", StringComparison.Ordinal) &&
                                                   icon.Length > 7);
    
    public (string sha1, long size) GetFileInfo(VehicleDefinition decoder)
    {
        FileInfo fileInfo = null;
        if (vehicles.TryGetValue(decoder, out var decFileInfo))
        {
            fileInfo = decFileInfo;
        }

        if (fileInfo == null)
        {
            return (string.Empty, 0);
        }

        var sha1 = ioService.GetSha1(fileInfo.FullName);
        return (sha1, fileInfo.Length);
    }
    
}