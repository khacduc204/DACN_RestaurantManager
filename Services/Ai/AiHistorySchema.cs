using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services.Ai;
public static class AiHistorySchema
{
    public static async Task VerifyAsync(KDContext db,CancellationToken ct=default)
    {
        var connection=db.Database.GetDbConnection();var opened=connection.State!=System.Data.ConnectionState.Open;
        if(opened)await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var cmd=connection.CreateCommand();cmd.CommandText="""
SELECT
(SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'tblAiConversation',N'tblAiMessage',N'tblAiAction')),
(SELECT COUNT(*) FROM sys.columns WHERE object_id IN(OBJECT_ID(N'dbo.tblAiConversation'),OBJECT_ID(N'dbo.tblAiMessage'),OBJECT_ID(N'dbo.tblAiAction'))),
(SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblAiConversation'),OBJECT_ID(N'dbo.tblAiMessage'),OBJECT_ID(N'dbo.tblAiAction')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0),
(SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblAiConversation'),OBJECT_ID(N'dbo.tblAiMessage'),OBJECT_ID(N'dbo.tblAiAction')) AND is_disabled=0 AND is_not_trusted=0),
(SELECT COUNT(*) FROM sys.columns WHERE object_id IN(OBJECT_ID(N'dbo.tblAiConversation'),OBJECT_ID(N'dbo.tblAiAction')) AND system_type_id=189 AND is_nullable=0),
(SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblAiConversation'),OBJECT_ID(N'dbo.tblAiMessage'),OBJECT_ID(N'dbo.tblAiAction')) AND index_id>0 AND is_disabled=0),
(SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblAiMessage') AND name=N'IX_tblAiMessage_ConversationId_ClientRequestId' AND is_unique=1 AND has_filter=1);
""";
            await using var reader=await cmd.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct)||!Enumerable.Range(0,7).All(i=>reader.GetInt32(i)==new[]{3,25,3,5,2,7,1}[i]))throw new InvalidOperationException("AI history schema chưa sẵn sàng. Không tự tạo bảng hoặc migrate.");
        }finally{if(opened)await db.Database.CloseConnectionAsync();}
    }
}
