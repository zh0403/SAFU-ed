// TEMPORARY – M1 (WF) will replace this file
namespace SafuEd.Api.Shell;

/// <summary>Photo features that WF will build with Rekognition and S3.</summary>
public interface IPhotoService
{
    /// <summary>Rekognition's labels for a photo in the S3 bucket.</summary>
    Task<List<string>> DetectLabels(string photoKey);

    /// <summary>A temporary link for viewing the photo. Called for every batch in a list, so keep it fast.</summary>
    string? GetPhotoUrl(string photoKey);
}

public class PhotoService : IPhotoService
{
    public Task<List<string>> DetectLabels(string photoKey) => Task.FromResult(new List<string>());
    public string? GetPhotoUrl(string photoKey) => null;
}
