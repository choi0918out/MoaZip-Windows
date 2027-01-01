using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

static class RepackSample {
    internal static byte[] Image(string kind,bool fakeHeader=false) {
        if(kind=="WebP")return System.Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA");
        using(var stream=new MemoryStream())
        using(var bitmap=new Bitmap(3,2)) {
            bitmap.SetPixel(1,1,Color.DodgerBlue);
            bitmap.Save(stream,kind=="JPG"?ImageFormat.Jpeg:ImageFormat.Png);
            var bytes=stream.ToArray();
            if(kind=="PNG")return bytes;
            // Match the reported offset with two JPEG comment segments.
            int padding=74625-bytes.Length;
            using(var jpeg=new MemoryStream()) {
                jpeg.Write(bytes,0,2);
                foreach(int length in new[]{40000,padding-40000}) {
                    var comment=new byte[length];
                    comment[0]=255;comment[1]=254;
                    comment[2]=(byte)((length-2)>>8);comment[3]=(byte)(length-2);
                    if(fakeHeader){comment[4]=80;comment[5]=75;comment[6]=3;comment[7]=4;}
                    jpeg.Write(comment,0,length);
                }
                jpeg.Write(bytes,2,bytes.Length-2);
                return jpeg.ToArray();
            }
        }
    }
    internal static void Wrap(string file,byte[] prefix,params byte[] tail) {
        File.WriteAllBytes(file,prefix.Concat(File.ReadAllBytes(file)).Concat(tail).ToArray());
    }
}
