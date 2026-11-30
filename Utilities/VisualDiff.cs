using OpenCvSharp;
namespace AutodeskLocalizationPilot.Utilities;
public static class VisualDiff
{
    public static double SaveDifference(string english,string german,string output)
    {
        using var a=Cv2.ImRead(english);
        using var b=Cv2.ImRead(german);
        if(a.Empty()||b.Empty()) throw new InvalidOperationException("Screenshot missing");
        using var resized=new Mat(); Cv2.Resize(b,resized,a.Size());
        using var diff=new Mat(); Cv2.Absdiff(a,resized,diff);
        using var gray=new Mat(); Cv2.CvtColor(diff,gray,ColorConversionCodes.BGR2GRAY);
        using var mask=new Mat(); Cv2.Threshold(gray,mask,25,255,ThresholdTypes.Binary);
        Cv2.ImWrite(output,diff);
        return (double)Cv2.CountNonZero(mask)/(mask.Rows*mask.Cols);
    }
}
