using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Models;
public partial class KDContext
{
    public DbSet<tblAiConversation> AiConversations=>Set<tblAiConversation>();
    public DbSet<tblAiMessage> AiMessages=>Set<tblAiMessage>();
    public DbSet<tblAiAction> AiActions=>Set<tblAiAction>();
    private static void ConfigureAi(ModelBuilder m)
    {
        m.Entity<tblAiConversation>(e=>{
            e.ToTable("tblAiConversation","dbo",t=>t.HasCheckConstraint("CK_tblAiConversation_Title","LEN(LTRIM(RTRIM(Title)))>0 AND UpdatedAtUtc>=CreatedAtUtc"));e.HasKey(x=>x.Id);
            e.Property(x=>x.Title).HasMaxLength(200);e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.IdUser).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x=>new{x.IdUser,x.UpdatedAtUtc,x.Id});
        });
        m.Entity<tblAiMessage>(e=>{
            e.ToTable("tblAiMessage","dbo",t=>{t.HasCheckConstraint("CK_tblAiMessage_Role","Role IN(1,2)");t.HasCheckConstraint("CK_tblAiMessage_Content","DATALENGTH(Content) BETWEEN 2 AND 24000 AND (InputTokens IS NULL OR InputTokens>=0) AND (OutputTokens IS NULL OR OutputTokens>=0)");});
            e.HasKey(x=>x.Id);e.Property(x=>x.Content).IsRequired();e.Property(x=>x.Model).HasMaxLength(100);
            e.HasOne<tblAiConversation>().WithMany().HasForeignKey(x=>x.ConversationId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x=>new{x.ConversationId,x.Id});e.HasIndex(x=>new{x.ConversationId,x.ClientRequestId}).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        });
        m.Entity<tblAiAction>(e=>{
            e.ToTable("tblAiAction","dbo",t=>{t.HasCheckConstraint("CK_tblAiAction_Codes","ActionType IN(1,2,3) AND Status IN(0,1,2,3)");t.HasCheckConstraint("CK_tblAiAction_Payload","ISJSON(PayloadJson)=1 AND DATALENGTH(PayloadJson)<=16000 AND ExpiresAtUtc>CreatedAtUtc");});
            e.HasKey(x=>x.Id);e.Property(x=>x.ResultReference).HasMaxLength(200);e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne<tblAiConversation>().WithMany().HasForeignKey(x=>x.ConversationId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x=>new{x.ConversationId,x.Status,x.ExpiresAtUtc});
        });
    }
}
