using FellowOakDicom;
using FellowOakDicom.Serialization;

namespace RadPlan.Connectors.DicomWeb.Tests;

/// <summary>
/// Synthetic DICOM fixtures for DICOMweb tests. Produces deterministic Part 10 bytes and DICOM JSON
/// with no PHI (synthetic UIDs only). This is the independent oracle for connector behaviour.
/// </summary>
internal static class DicomWebTestFixture
{
    public const string CtSopClass = "1.2.840.10008.5.1.4.1.1.2";
    public const string MrSopClass = "1.2.840.10008.5.1.4.1.1.4";

    public static DicomDataset CreateImageDataset(string sopClassUid, string sopUid, string studyUid, string seriesUid, string modality) => new()
    {
        { DicomTag.SOPClassUID, sopClassUid },
        { DicomTag.SOPInstanceUID, sopUid },
        { DicomTag.StudyInstanceUID, studyUid },
        { DicomTag.SeriesInstanceUID, seriesUid },
        { DicomTag.Modality, modality },
        { DicomTag.InstanceNumber, "1" },
    };

    public static byte[] Serialize(DicomDataset dataset)
    {
        using var stream = new MemoryStream();
        new DicomFile(dataset).Save(stream);
        return stream.ToArray();
    }

    public static string ToJson(DicomDataset dataset)
        => DicomJson.ConvertDicomToJson(dataset, writeTagsAsKeywords: false, formatIndented: false);

    public static string ToJsonArray(IEnumerable<DicomDataset> datasets)
        => DicomJson.ConvertDicomToJson(datasets, writeTagsAsKeywords: false, formatIndented: false);

    /// <summary>Builds a STOW-RS response dataset that references one stored SOP instance.</summary>
    public static DicomDataset CreateStowResponse(params string[] sopInstanceUids)
    {
        var dataset = new DicomDataset();
        var sequence = new DicomSequence(DicomTag.ReferencedSOPSequence);
        foreach (var uid in sopInstanceUids)
        {
            sequence.Items.Add(new DicomDataset
            {
                { DicomTag.ReferencedSOPClassUID, CtSopClass },
                { DicomTag.ReferencedSOPInstanceUID, uid },
            });
        }

        dataset.Add(sequence);
        return dataset;
    }
}
