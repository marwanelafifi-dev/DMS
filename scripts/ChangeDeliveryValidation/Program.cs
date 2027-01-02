// Run inside the isolated API container. Capture messages as local .eml files.
using System.Net.Mail;
using Microsoft.AspNetCore.DataProtection;
using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
var connection = config.GetConnectionString("Default") ?? throw new Exception("Validation connection missing");
if (new NpgsqlConnectionStringBuilder(connection).Database != "pcar_validation_151")
    throw new Exception("This test requires the disposable pcar_validation_151 database.");
var services = new ServiceCollection();
services.AddLogging();
services.AddDbContext<DmsContext>(o => o.UseNpgsql(connection));
services.AddScoped<AuditService>();
using var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();
var db = scope.ServiceProvider.GetRequiredService<DmsContext>();
var directory = Directory.CreateTempSubdirectory("cr-mail-").FullName;
var mail = new PickupMail(provider.GetRequiredService<IServiceScopeFactory>(),config,directory);
var reminders = new ChangeNotices(db,mail,null!,config,NullLogger<ChangeNotices>.Instance);
var sample = await db.ChangeRequests.AsNoTracking().Where(c=>c.Title.StartsWith("Acceptance ") && c.Status=="closed").OrderByDescending(c=>c.CreatedAt).FirstAsync();
var today = await reminders.Today();
var c = new DmsChangeRequest {Id=Guid.NewGuid(),Number="TEST-"+Guid.NewGuid(),Title="Deadline validation",DepartmentId=sample.DepartmentId,
    OwnerId=sample.OwnerId,RequesterId=sample.RequesterId,Status="approved",TargetDate=today.AddDays(3),ReviewDate=today,CreatedAt=DateTime.UtcNow,UpdatedAt=DateTime.UtcNow};
db.ChangeRequests.Add(c);await db.SaveChangesAsync();
async Task<int> Count(Guid user) => await db.Notifications.CountAsync(n=>n.ChangeRequestId==c.Id && n.UserId==user);
void Check(bool ok,string msg){if(!ok)throw new Exception(msg);}
await reminders.Scan();await reminders.Scan();
Check(await Count(c.OwnerId)==1,"Lead reminder must be delivered once.");
c.TargetDate=today;await db.SaveChangesAsync();await reminders.Scan();
Check(await Count(c.OwnerId)==2,"On-date owner notification missing.");
c.Status="implemented";c.ReviewDate=today.AddDays(-8);await db.SaveChangesAsync();await reminders.Scan();await reminders.Scan();
Check(await Count(c.OwnerId)==3,"Overdue review must notify the owner once.");
Check(await (from n in db.Notifications join u in db.Users on n.UserId equals u.UserId where n.ChangeRequestId==c.Id && u.Role=="Quality" select n).AnyAsync(),"Quality escalation missing.");
for(var i=0;i<30 && !await db.AuditTrails.AnyAsync(e=>e.Action=="NOTIFICATION_SENT" && e.Metadata!.RootElement.GetProperty("Source").GetString()=="change_request" && e.Metadata.RootElement.GetProperty("RelatedId").GetString()==c.Id.ToString());i++)
    await reminders.Deliver();
Check(Directory.EnumerateFiles(directory,"*.eml").Any(),"No captured CR message.");
Check(await db.AuditTrails.AnyAsync(e=>e.Metadata!.RootElement.GetProperty("RelatedId").GetString()==c.Id.ToString() && e.Metadata.RootElement.GetProperty("Channel").GetString()=="email"),"Missing delivery history.");
await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dms_cr_reminder_claims SET claimed_on={today.AddDays(-7)},stage='overdue-prior' WHERE change_request_id={c.Id} AND stage LIKE 'overdue-%'");
await reminders.Scan();Check(await Count(c.OwnerId)==4,"Weekly repeat missing.");
c.EvaluatedAt=DateTime.UtcNow;await db.SaveChangesAsync();await reminders.Scan();Check(await Count(c.OwnerId)==4,"Evaluated CR still receives reminders.");
var auditor = await db.Users.Where(u=>u.Role=="Auditor" && u.Email.EndsWith("@example.invalid") && u.IsActive).FirstAsync();
var finding = await db.Tasks.FirstAsync(t=>t.TaskType=="pcar" && t.Title.StartsWith("Validation ") && t.SubmittedById!=auditor.UserId && t.AssignedToId!=auditor.UserId);
var notifier = new NotificationService(db,mail,new AccessOverrideService(db),scope.ServiceProvider.GetRequiredService<AuditService>(),config,NullLogger<NotificationService>.Instance);
await notifier.NotifyPcarVerifiersAsync(finding.ManagerId ?? sample.RequesterId,finding.TaskId,"PCAR evidence submitted for verification",finding.Title);
Check(await db.AuditTrails.AnyAsync(e=>e.Action=="NOTIFICATION_SENT" && e.Metadata!.RootElement.GetProperty("Source").GetString()=="pcar_evidence_submitted" &&
    e.Metadata.RootElement.GetProperty("RelatedId").GetString()==finding.TaskId.ToString() && e.Metadata.RootElement.GetProperty("RecipientId").GetString()==auditor.UserId.ToString()),"Missing captured Auditor email.");
Console.WriteLine("Validation passed: both deadlines, duplicate suppression, Quality escalation, owner evaluation cutoff, CR email and Auditor P-CAR email captured locally.");

sealed class PickupMail(IServiceScopeFactory scopes,IConfiguration config,string directory) : EmailService(scopes,config,NullLogger<EmailService>.Instance,new EphemeralDataProtectionProvider())
{
    public override Task<EmailNotificationConfig> LoadConfigAsync() => Task.FromResult(new EmailNotificationConfig("test","sender@example.invalid",Guid.NewGuid().ToString(),"DMS validation"));
    protected override SmtpClient CreateMailClient(EmailNotificationConfig _) => new(){DeliveryMethod=SmtpDeliveryMethod.SpecifiedPickupDirectory,PickupDirectoryLocation=directory};
}
