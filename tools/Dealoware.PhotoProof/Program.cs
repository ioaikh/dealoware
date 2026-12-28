using Dealoware.PhotoProof;

if (args is not ["make", var folder])
{
    Console.Error.WriteLine("usage: Dealoware.PhotoProof make <folder>");
    return 2;
}

LargestPhotos.Make(folder);
return 0;
