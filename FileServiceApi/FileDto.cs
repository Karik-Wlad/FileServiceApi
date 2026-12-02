namespace FileServiceApi
{
    public class FileDto
    {
        public int Id { get; set; }
        public string Filename { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public bool IsOwner { get; set; }
        public bool CanEdit { get; set; }
    }
}