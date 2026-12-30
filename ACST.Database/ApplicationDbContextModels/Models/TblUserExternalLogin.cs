namespace ACST.Database.ApplicationDbContextModels.Models
{
    public partial class TblUserExternalLogin
    {
        public string Provider { get; set; } = null!;

        public string SubjectId { get; set; } = null!;

        public int UserId { get; set; }

        public DateTime CreatedAt { get; set; }

        public virtual TblUser User { get; set; } = null!;
    }
}
