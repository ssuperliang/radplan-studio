using FellowOakDicom;

namespace RadPlan.Connectors.DicomFolder.Tests;

/// <summary>
/// Programmatic synthetic DICOM fixture generator (independent oracle, PHI-free test data). Each
/// fixture is a valid DICOM Part 10 dataset with deterministic UIDs and provenance; SOP Instance
/// UIDs are preserved end-to-end so parser tests can assert identity and content hashing.
/// </summary>
public static class SyntheticDicomFixture
{
    public const string CtSopClass = "1.2.840.10008.5.1.4.1.1.2";
    public const string MrSopClass = "1.2.840.10008.5.1.4.1.1.4";
    public const string RtStructureSetSopClass = "1.2.840.10008.5.1.4.1.1.481.3";
    public const string RtPlanSopClass = "1.2.840.10008.5.1.4.1.1.481.5";
    public const string RtDoseSopClass = "1.2.840.10008.5.1.4.1.1.481.2";

    public const string PatientId = "PID-0001";
    public const string PatientIdIssuer = "TEST-ISSUER";
    public const string PatientName = "Doe^Jane";
    public const string PatientBirthDate = "19700101";
    public const string PatientSex = "O";

    public static byte[] CreateImage(
        string sopClassUid, string modality, string studyUid, string seriesUid, string sopUid, string seriesDescription = "Synthetic series") =>
        Save(BaseDataset(sopClassUid, sopUid, modality, studyUid, seriesUid, seriesDescription));

    public static byte[] CreateRtss(string studyUid, string seriesUid, string sopUid, params string[] referencedImageUids)
    {
        var contourImageItems = referencedImageUids
            .Select(uid => new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, uid } })
            .ToArray();

        var seriesItem = new DicomDataset { { DicomTag.SeriesInstanceUID, seriesUid } };
        seriesItem.Add(new DicomSequence(DicomTag.ContourImageSequence, contourImageItems));

        var studyItem = new DicomDataset { { DicomTag.StudyInstanceUID, studyUid } };
        studyItem.Add(new DicomSequence(DicomTag.RTReferencedSeriesSequence, seriesItem));

        var frameOfReferenceItem = new DicomDataset { { DicomTag.FrameOfReferenceUID, "1.2.826.0.1.3680043.10.555.999" } };
        frameOfReferenceItem.Add(new DicomSequence(DicomTag.RTReferencedStudySequence, studyItem));

        var ds = BaseDataset(RtStructureSetSopClass, sopUid, "RTSTRUCT", studyUid, seriesUid);
        ds.Add(new DicomSequence(DicomTag.ReferencedFrameOfReferenceSequence, frameOfReferenceItem));
        return Save(ds);
    }

    public static byte[] CreateRtPlan(string studyUid, string seriesUid, string sopUid, string referencedRtssUid)
    {
        var referenceItem = new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, referencedRtssUid } };
        var ds = BaseDataset(RtPlanSopClass, sopUid, "RTPLAN", studyUid, seriesUid);
        ds.Add(new DicomSequence(DicomTag.ReferencedStructureSetSequence, referenceItem));
        return Save(ds);
    }

    public static byte[] CreateRtDose(string studyUid, string seriesUid, string sopUid, string referencedPlanUid)
    {
        var referenceItem = new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, referencedPlanUid } };
        var ds = BaseDataset(RtDoseSopClass, sopUid, "RTDOSE", studyUid, seriesUid);
        ds.Add(new DicomSequence(DicomTag.ReferencedRTPlanSequence, referenceItem));
        return Save(ds);
    }

    private static DicomDataset BaseDataset(
        string sopClassUid, string sopUid, string modality, string studyUid, string seriesUid, string seriesDescription = "Synthetic series") => new()
    {
        { DicomTag.SOPClassUID, sopClassUid },
        { DicomTag.SOPInstanceUID, sopUid },
        { DicomTag.PatientID, PatientId },
        { DicomTag.IssuerOfPatientID, PatientIdIssuer },
        { DicomTag.PatientName, PatientName },
        { DicomTag.PatientBirthDate, PatientBirthDate },
        { DicomTag.PatientSex, PatientSex },
        { DicomTag.StudyInstanceUID, studyUid },
        { DicomTag.SeriesInstanceUID, seriesUid },
        { DicomTag.StudyDate, "20240101" },
        { DicomTag.StudyDescription, "Synthetic study" },
        { DicomTag.SeriesDescription, seriesDescription },
        { DicomTag.Modality, modality },
        { DicomTag.InstanceNumber, "1" },
    };

    private static byte[] Save(DicomDataset dataset)
    {
        var file = new DicomFile(dataset);
        using var stream = new MemoryStream();
        file.Save(stream);
        return stream.ToArray();
    }
}
