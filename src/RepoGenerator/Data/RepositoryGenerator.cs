using Microsoft.Extensions.Logging;
using org.bidib.Net.Core.Services.Interfaces;
using org.bidib.Net.DecoderDB.Models.Decoder;
using org.bidib.Net.DecoderDB.Models.Detection;
using org.bidib.Net.DecoderDB.Models.Firmware;
using org.bidib.Net.DecoderDB.Models.Manufacturers;
using org.bidib.Net.DecoderDB.Models.Sync;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web;
using DecoderInfo = org.bidib.Net.DecoderDB.Models.Sync.DecoderInfo;

namespace org.bidib.DecocderDB.RepoGenerator.Data;

public class RepositoryGenerator(
    IFirmwareRepository firmwareRepository,
    IDecoderRepository decoderRepository,
    IVehicleRepository vehicleRepository,
    IIoService ioService,
    IJsonService jsonService,
    ILogger<RepositoryGenerator> logger)
    : IRepositoryGenerator
{
    private const string ShortDateFormat = "yyyy-MM-dd";

    public void Generate(string outputPath, string baseUri, string repositoryPath)
    {
        var response = new DecoderDbInfo { Version = 7 };

        if (string.IsNullOrEmpty(baseUri))
        {
            var di = new DirectoryInfo(outputPath);
            baseUri = di.FullName;
        }

        response.DecoderDetections = GetDecoderDetection(repositoryPath, baseUri);
        response.Manufacturers = GetManufacturers(repositoryPath, baseUri);

        var (decoderInfos, decoderDetails, decoderImageInfos) = GetDecoderInfos(baseUri);
        var decFirmwareInfo = GetFirmwareInfo(baseUri);
        response.Decoders = decoderInfos;
        response.Firmware = decFirmwareInfo;
        var (vehicleInfos, vehicleDetails, vehicleImageInfos) = GetVehicleInfos(baseUri);
        response.Vehicles = vehicleInfos;
        response.Images = [.. decoderImageInfos, .. vehicleImageInfos];

        WriteData(outputPath, response, decoderDetails, vehicleDetails);
    }

    private (VehicleInfo[] vehicleInfos, VehicleDetails[] vehicleDetails, ImageInfo[] imageInfos) GetVehicleInfos(
        string baseUri)
    {
        var vehicleInfos = new List<VehicleInfo>();
        var vehicleDetails = new List<VehicleDetails>();
        var imageInfos = new Dictionary<string, ImageInfo>();

        foreach (var vehicle in vehicleRepository.Vehicles)
        {
            var (sha1, size) = vehicleRepository.GetFileInfo(vehicle);

            var manufacturerPath = GetManufacturerPath(vehicle.ManufacturerId, vehicle.ManufacturerExtendedId);
            var link = new Uri($"{baseUri}/vehicles/{manufacturerPath}/{HttpUtility.UrlEncode(vehicle.SourceFile)}",
                                UriKind.RelativeOrAbsolute);

            var vehicleInfo = new VehicleInfo
            {
                Name = vehicle.Name,
                FileName = vehicle.SourceFile,
                Link = link,
                Sha1 = sha1,
                FileSize = size,
                ManufacturerId = vehicle.ManufacturerId,
                ManufacturerExtendedId = vehicle.ManufacturerExtendedId,
                LastUpdate = vehicle.Version.LastUpdate,
            };

            vehicleInfos.Add(vehicleInfo);

            var vehicleDetail = new VehicleDetails
            {
                Id = vehicle.Id,
                Name = vehicle.Name,
                Type = vehicle.Type,
                Gauge = vehicle.Gauge,
                Length = vehicle.Length,
                Width = vehicle.Width,
                Height = vehicle.Height,
                Image = vehicle.Images?.FirstOrDefault(),
                FunctionCount = vehicle.Functions?.Length ?? 0,
                ManufacturerId = vehicle.ManufacturerId,
                ManufacturerExtendedId = vehicle.ManufacturerExtendedId,
                LookupKey = vehicle.LookupKey,
                Link = link,
                LastUpdate = vehicle.Version.LastUpdate,
                Sha1 = sha1,
                FileSize = size
            };

            vehicleDetails.Add(vehicleDetail);

            foreach (var image in vehicle.Images ?? [])
            {
                var (imgSha1, imgSize) = vehicleRepository.GetImageFileInfo(image);

                var imageInfo = new ImageInfo
                {
                    Name = image,
                    FileName = image,
                    Link = new Uri($"{baseUri}/vehicles/{manufacturerPath}/images/{HttpUtility.UrlEncode(image)}", UriKind.RelativeOrAbsolute),
                    Sha1 = imgSha1,
                    FileSize = imgSize,
                    SourceType = ImageSourceType.Vehicle,
                    ManufacturerId = vehicle.ManufacturerId,
                    ManufacturerExtendedId = vehicle.ManufacturerExtendedId
                };

                imageInfos.TryAdd(imageInfo.Sha1, imageInfo);
            }

            foreach (var function in vehicle.Functions ?? [])
            {
                var icon = GetFunctionImageInfo(function.Icon, baseUri, manufacturerPath, vehicle.ManufacturerId,
                    vehicle.ManufacturerExtendedId);
                if (icon != null)
                {
                    imageInfos.TryAdd(icon.Sha1, icon);
                }

                var iconActive = GetFunctionImageInfo(function.IconActive, baseUri, manufacturerPath,
                    vehicle.ManufacturerId, vehicle.ManufacturerExtendedId);
                if (iconActive != null)
                {
                    imageInfos.TryAdd(iconActive.Sha1, iconActive);
                }
            }
        }

        return ([.. vehicleInfos.OrderBy(x => x.Name)],
            [.. vehicleDetails.OrderBy(x => x.Name)],
            [.. imageInfos.Values.OrderBy(x => x.Name)]);
    }

    private ImageInfo GetFunctionImageInfo(string imageName, string baseUri, string manufacturerPath,
        byte manufacturerId, ushort manufacturerExtendedId)
    {
        if (string.IsNullOrEmpty(imageName))
        {
            return null;
        }

        var split = imageName.Split(':');
        if (split.Length != 2)
        {
            return null;
        }

        var (imgSha1, imgSize) = vehicleRepository.GetImageFileInfo(split[1]);

        var imageType = split[0].ToLowerInvariant().Equals("lib", StringComparison.InvariantCultureIgnoreCase)
            ? ImageSourceType.VehicleFunction
            : ImageSourceType.Vehicle;

        var link = imageType == ImageSourceType.VehicleFunction
            ? new Uri($"{baseUri}/vehicles/icons/{HttpUtility.UrlEncode(split[1])}", UriKind.RelativeOrAbsolute)
            : new Uri($"{baseUri}/vehicles/{manufacturerPath}/images/{HttpUtility.UrlEncode(split[1])}", UriKind.RelativeOrAbsolute);

        return new ImageInfo
        {
            Name = split[1],
            FileName = split[1],
            Link = link,
            Sha1 = imgSha1,
            FileSize = imgSize,
            SourceType = imageType,
            ManufacturerId = manufacturerId,
            ManufacturerExtendedId = manufacturerExtendedId
        };
    }

    private ManufacturersInfo GetManufacturers(string repoPath, string baseUri)
    {
        var fileName = "Manufacturers.json";
        var info = new ManufacturersInfo
        {
            FileName = fileName,
        };

        var filePath = ioService.GetPath(repoPath, fileName);
        if (!ioService.FileExists(filePath))
        {
            return info;
        }

        var fileInfo = new FileInfo(filePath);
        info.FileSize = fileInfo.Length;
        info.Link = new Uri($"{baseUri}/{HttpUtility.UrlEncode(fileName)}", UriKind.RelativeOrAbsolute);
        info.Sha1 = ioService.GetSha1(filePath);

        var detection = jsonService.LoadFromFile<ManufacturersList>(filePath);
        if (detection == null)
        {
            return info;
        }

        info.LastUpdate = detection.Version.LastUpdate;
        info.NmraListDate = detection.Version.ListDate.ToString(ShortDateFormat, CultureInfo.CurrentCulture);
        return info;
    }

    private BaseInfo GetDecoderDetection(string repoPath, string baseUri)
    {
        var fileName = "DecoderDetection.json";
        var info = new BaseInfo
        {
            FileName = fileName
        };

        var filePath = ioService.GetPath(repoPath, fileName);
        if (!ioService.FileExists(filePath))
        {
            return info;
        }

        var fileInfo = new FileInfo(filePath);
        info.FileSize = fileInfo.Length;
        info.Link = new Uri($"{baseUri}/{HttpUtility.UrlEncode(fileName)}", UriKind.RelativeOrAbsolute);
        info.Sha1 = ioService.GetSha1(filePath);

        var detection = jsonService.LoadFromFile<DecoderDetection>(filePath);
        if (detection == null)
        {
            return info;
        }

        info.LastUpdate = detection.Version.LastUpdate;
        return info;
    }

    private (DecoderInfo[] decoderInfos, DecoderDetails[] decoderDetails, ImageInfo[] imageInfos) GetDecoderInfos(
        string baseUri)
    {
        var decoderInfos = new List<DecoderInfo>();
        var decoderDetails = new List<DecoderDetails>();
        var imageInfos = new Dictionary<string, ImageInfo>();

        foreach (var definition in decoderRepository.Decoders)
        {
            var manufacturerPath = GetManufacturerPath(definition.Decoder.ManufacturerId,
                definition.Decoder.ManufacturerExtendedId);

            var decoderInfo = MapDecoderInfo(baseUri, definition, manufacturerPath);

            decoderInfos.Add(decoderInfo);

            var details = new DecoderDetails
            {
                Name = definition.Decoder.Name,
                Type = definition.Decoder.Type,
                TypeIds = definition.Decoder.TypeIds,
                ManufacturerId = definition.Decoder.ManufacturerId,
                ManufacturerExtendedId = definition.Decoder.ManufacturerExtendedId,
                FileName = decoderInfo.FileName,
                Link = decoderInfo.Link,
                Sha1 = decoderInfo.Sha1,
                LastUpdate = definition.Version.LastUpdate,
                FileSize = decoderInfo.FileSize,
                Width = definition.Decoder.Specifications?.Dimensions?.Width,
                Height = definition.Decoder.Specifications?.Dimensions?.Height,
                Length = definition.Decoder.Specifications?.Dimensions?.Length,
                MaxTotalCurrent = definition.Decoder.Specifications?.Electrical?.MaxTotalCurrent,
                MaxVoltage = definition.Decoder.Specifications?.Electrical?.MaxVoltage,
                FunctionOutputs = definition.Decoder.Specifications?.Electrical?.FunctionOutputs
            };

            decoderDetails.Add(details);

            if (definition.Decoder.Images == null)
            {
                continue;
            }

            foreach (var image in definition.Decoder.Images)
            {
                var (imgSha1, imgSize) = decoderRepository.GetFileInfo(image);

                var imageInfo = new ImageInfo
                {
                    Name = image.Name,
                    ManufacturerId = definition.Decoder.ManufacturerId,
                    ManufacturerExtendedId = definition.Decoder.ManufacturerExtendedId,
                    FileName = image.Name,
                    Link = new Uri($"{baseUri}/decoder/{manufacturerPath}/images/{HttpUtility.UrlEncode(image.Name)}", UriKind.RelativeOrAbsolute),
                    Sha1 = imgSha1,
                    LastUpdate = image.LastModified,
                    FileSize = imgSize
                };

                imageInfos.TryAdd(imageInfo.Sha1, imageInfo);
            }
        }


        return ([.. decoderInfos.OrderBy(x => x.FileName)],
            [.. decoderDetails.OrderBy(x => x.FileName)],
            [.. imageInfos.Values.OrderBy(x => x.Name)]);
    }

    private static string GetManufacturerPath(byte manufacturerId, ushort manufacturerExtendedId)
    {
        var manufacturerPath = $"{manufacturerId}";
        if (manufacturerExtendedId > 0)
        {
            manufacturerPath += $"_{manufacturerExtendedId}";
        }

        return manufacturerPath;
    }

    private DecoderInfo MapDecoderInfo(string baseUri, DecoderDefinition definition, string manufacturerPath)
    {
        var (sha1, size) = decoderRepository.GetFileInfo(definition);

        return new DecoderInfo
        {
            Name = definition.Decoder.Name,
            ManufacturerId = definition.Decoder.ManufacturerId,
            ManufacturerExtendedId = definition.Decoder.ManufacturerExtendedId,
            FileName = definition.SourceFile,
            Link = new Uri($"{baseUri}/decoder/{manufacturerPath}/{HttpUtility.UrlEncode(definition.SourceFile)}", UriKind.RelativeOrAbsolute),
            Sha1 = sha1,
            LastUpdate = definition.Version.LastUpdate,
            Created = definition.Version.Created.ToString(ShortDateFormat, CultureInfo.CurrentCulture),
            FileSize = size
        };
    }

    private FirmwareInfo[] GetFirmwareInfo(string baseUri)
    {
        var firmwareInfos = new List<FirmwareInfo>();

        foreach (var firmware in firmwareRepository.Firmwares)
        {
            var firmwareInfo = MapFirmwareInfo(baseUri, firmware);

            firmwareInfos.Add(firmwareInfo);
        }

        return [.. firmwareInfos.OrderBy(x => x.FileName)];
    }

    private FirmwareInfo MapFirmwareInfo(string baseUri, FirmwareDefinition firmware)
    {
        var (sha1, size) = firmwareRepository.GetFileInfo(firmware);

        var manufacturerPath =
            GetManufacturerPath(firmware.Firmware.ManufacturerId, firmware.Firmware.ManufacturerExtendedId);

        var firmwareInfo = new FirmwareInfo
        {
            ManufacturerId = firmware.Firmware.ManufacturerId,
            ManufacturerExtendedId = firmware.Firmware.ManufacturerExtendedId,
            FileName = firmware.SourceFile,
            Link = new Uri($"{baseUri}/firmware/{manufacturerPath}/{HttpUtility.UrlEncode(firmware.SourceFile)}", UriKind.RelativeOrAbsolute),
            Sha1 = sha1,
            LastUpdate = firmware.Version.LastUpdate,
            Created = firmware.Version.Created.ToString(ShortDateFormat, CultureInfo.CurrentCulture),
            Version = firmware.Firmware.Version,
            VersionExtension = firmware.Firmware.VersionExtension,
            FileSize = size,
            Decoder =
            [
                .. firmware.Firmware.Decoders.Select(d => new DecoderReference
                {
                    Name = d.Name,
                    //Type = d.Type,
                    //TypeIds = d.TypeIds
                })
            ]
        };
        return firmwareInfo;
    }

    private void WriteData(string outputPath, DecoderDbInfo response, DecoderDetails[] decoderDetails,
        VehicleDetails[] vehicleDetails)
    {
        outputPath = new DirectoryInfo(string.IsNullOrEmpty(outputPath) ? "." : outputPath).FullName;

        SaveJsonData(outputPath, response);

        SaveDecoderDetails(outputPath, decoderDetails);

        SaveFirmwareDetails(outputPath, response);

        SaveVehicleDetails(outputPath, vehicleDetails);
    }

    private void SaveVehicleDetails(string outputPath, VehicleDetails[] vehicleDetails)
    {
        var directory = ioService.GetPath(outputPath, "vehicles");
        ioService.CreateDirectory(directory);
        var file = ioService.GetPath(directory, "vehicleDetails.json");
        if (!jsonService.SaveToFile(vehicleDetails, file))
        {
            throw new InvalidDataException($"vehicleDetails.json could not be generated at '{file}'.");
        }

        logger.LogInformation("vehicleDetails.json info generated at {Path} ({Length})", file,
            new FileInfo(file).Length);
    }

    private void SaveFirmwareDetails(string outputPath, DecoderDbInfo response)
    {
        var firmwareDirectoryPath = ioService.GetPath(outputPath, "firmware");
        ioService.CreateDirectory(firmwareDirectoryPath);
        var firmwareDetailsOutputFilePath = ioService.GetPath(firmwareDirectoryPath, "firmwareDetails.json");
        if (jsonService.SaveToFile(response.Firmware, firmwareDetailsOutputFilePath))
        {
            var jsonInfo = new FileInfo(firmwareDetailsOutputFilePath);
            logger.LogInformation("firmwareDetails.json info generated at {Path} ({Length})",
                firmwareDetailsOutputFilePath, jsonInfo.Length);
        }
        else
        {
            logger.LogWarning("firmwareDetails.json was not generated!");
        }
    }

    private void SaveDecoderDetails(string outputPath, DecoderDetails[] decoderDetails)
    {
        var decoderDirectoryPath = ioService.GetPath(outputPath, "decoder");
        ioService.CreateDirectory(decoderDirectoryPath);
        var detailsOutputFilePath = ioService.GetPath(decoderDirectoryPath, "decoderDetails.json");
        if (jsonService.SaveToFile(decoderDetails, detailsOutputFilePath))
        {
            var jsonInfo = new FileInfo(detailsOutputFilePath);
            logger.LogInformation("decoderDetails.json info generated at {Path} ({Length})", detailsOutputFilePath,
                jsonInfo.Length);
        }
        else
        {
            logger.LogWarning("decoderDetails.json was not generated!");
        }
    }

    private void SaveJsonData(string outputPath, DecoderDbInfo response)
    {
        var json2OutputFilePath = ioService.GetPath(outputPath, "repository.json");

        if (jsonService.SaveToFile(response, json2OutputFilePath))
        {
            var jsonInfo = new FileInfo(json2OutputFilePath);
            logger.LogInformation("Repository (json) info generated at {Path} ({Length})", json2OutputFilePath,
                jsonInfo.Length);
        }
        else
        {
            logger.LogWarning("repository.json was not generated!");
        }
    }
}