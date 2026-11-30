using System.Collections.Generic;
using org.bidib.Net.DecoderDB.Models.Vehicle;

namespace org.bidib.DecocderDB.RepoGenerator.Data;

public interface IVehicleRepository
{
    void Reload(string path);

    (string sha1, long size) GetFileInfo(VehicleDefinition decoder);
    
    (string sha1, long size) GetImageFileInfo(string imageName);
    
    ICollection<VehicleDefinition> Vehicles { get; }
}