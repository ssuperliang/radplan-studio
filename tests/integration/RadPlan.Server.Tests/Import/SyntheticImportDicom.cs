using FellowOakDicom;

namespace RadPlan.Server.Tests;

/// <summary>
/// Synthetic DICOM Part 10 fixtures for the staged import endpoint tests (T2.2.4). Deterministic
/// UIDs, PHI-free test identity, RT cross-references encoded exactly like the connector headers
/// extract them (contour image sequence, structure set / plan / dose reference sequences).
/// </summary>
public static class SyntheticImportDicom
{
    public const string CtSopClass = "1.2.840.10008.5.1.4.1.1.2";
    public const string RtStructureSetSopClass = "1.2.840.10008.5.1.4.1.1.481.3";
    public const string RtPlanSopClass = "1.2.840.10008.5.1.4.1.1.481.5";
    public const string RtDoseSopClass = "1.2.840.10008.5.1.4.1.1.481.2";

    public const string PatientIdentifier = "IMP-PID-0001";
    public const string PatientIssuer = "IMPORT-TEST-ISSUER";
    public const string PatientName = "Doe^Import";
    public const string PatientBirthDate = "19800202";
    public const string PatientSex = "F";

    public static byte[] CreateImage(
        string studyUid, string seriesUid, string sopUid, string frameOfReferenceUid, string seriesDescription = "Import CT") =>
        Save(BaseDataset(CtSopClass, sopUid, "CT", studyUid, seriesUid, seriesDescription)
            .Also(ds => ds.Add(DicomTag.FrameOfReferenceUID, frameOfReferenceUid)));

    public static byte[] CreateRtss(string studyUid, string seriesUid, string sopUid, params string[] referencedImageSopUids)
    {
        var contourImages = referencedImageSopUids
            .Select(uid => new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, uid } })
            .ToArray();
        var seriesItem = new DicomDataset { { DicomTag.SeriesInstanceUID, seriesUid } };
        seriesItem.Add(new DicomSequence(DicomTag.ContourImageSequence, contourImages));
        var studyItem = new DicomDataset { { DicomTag.StudyInstanceUID, studyUid } };
        studyItem.Add(new DicomSequence(DicomTag.RTReferencedSeriesSequence, seriesItem));
        var frameItem = new DicomDataset { { DicomTag.FrameOfReferenceUID, "1.2.840.10008.5.1.555123" } };
        frameItem.Add(new DicomSequence(DicomTag.RTReferencedStudySequence, studyItem));

        return Save(BaseDataset(RtStructureSetSopClass, sopUid, "RTSTRUCT", studyUid, seriesUid)
            .Also(ds => ds.Add(new DicomSequence(DicomTag.ReferencedFrameOfReferenceSequence, frameItem))));
    }

    public static byte[] CreateRtPlan(string studyUid, string seriesUid, string sopUid, string referencedRtssSopUid)
    {
        var referenceItem = new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, referencedRtssSopUid } };
        return Save(BaseDataset(RtPlanSopClass, sopUid, "RTPLAN", studyUid, seriesUid)
            .Also(ds => ds.Add(new DicomSequence(DicomTag.ReferencedStructureSetSequence, referenceItem))));
    }

    public static byte[] CreateRtDose(string studyUid, string seriesUid, string sopUid, string referencedPlanSopUid)
    {
        var referenceItem = new DicomDataset { { DicomTag.ReferencedSOPInstanceUID, referencedPlanSopUid } };
        return Save(BaseDataset(RtDoseSopClass, sopUid, "RTDOSE", studyUid, seriesUid)
            .Also(ds => ds.Add(new DicomSequence(DicomTag.ReferencedRTPlanSequence, referenceItem))));
    }

    /// <summary>Same SOP Instance UID as <see cref="CreateRtPlan"/> but different bytes (collision fixture).</summary>
    public static byte[] CreateRtPlanVariant(string studyUid, string seriesUid, string sopUid, string referencedRtssSopUid)
    {
        var original = CreateRtPlan(studyUid, seriesUid, sopUid, referencedRtssSopUid);
        var file = DicomFile.Open(new MemoryStream(original));
        file.Dataset.AddOrUpdate(DicomTag.SeriesDescription, "Tampered variant");
        using var stream = new MemoryStream();
        file.Save(stream);
        return stream.ToArray();
    }

    private static DicomDataset BaseDataset(
        string sopClassUid, string sopUid, string modality, string studyUid, string seriesUid, string seriesDescription = "Synthetic series") => new()
    {
        { DicomTag.SOPClassUID, sopClassUid },
        { DicomTag.SOPInstanceUID, sopUid },
        { DicomTag.PatientID, PatientIdentifier },
        { DicomTag.IssuerOfPatientID, PatientIssuer },
        { DicomTag.PatientName, PatientName },
        { DicomTag.PatientBirthDate, PatientBirthDate },
        { DicomTag.PatientSex, PatientSex },
        { DicomTag.StudyInstanceUID, studyUid },
        { DicomTag.SeriesInstanceUID, seriesUid },
        { DicomTag.StudyDate, "20240301" },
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

    private static DicomDataset Also(this DicomDataset dataset, Action<DicomDataset> configure)
    {
        configure(dataset);
        return dataset;
    }
}
