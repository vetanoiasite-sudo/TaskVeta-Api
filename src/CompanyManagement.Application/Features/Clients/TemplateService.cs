using CompanyManagement.Application.Common;
using CompanyManagement.Application.Features.Projects;
using CompanyManagement.Application.Features.Tasks;
using CompanyManagement.Domain.Entities;
using CompanyManagement.Domain.Enums;
using CompanyManagement.Domain.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace CompanyManagement.Application.Features.Clients;

public record TemplateFileDto(int Id, string FileName, string ContentType, long SizeBytes, AttachmentKind Kind, int UploadedByUserId,
    string UploadedByName, DateTime CreatedAt);

public record TemplateDto(int Id, string Title, string? Description, ProjectDocumentCategory Category, IReadOnlyList<TemplateFileDto> Files,
    long TotalSizeBytes, int UploadedByUserId, string UploadedByName, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>A file sent to the template endpoints (the controller owns the stream).</summary>
public record TemplateUpload(string FileName, string? ContentType, long Size, Stream Content);

public record UpdateTemplateRequest(string Title, string? Description, ProjectDocumentCategory Category);

public class UpdateTemplateRequestValidator : AbstractValidator<UpdateTemplateRequest>
{
    public UpdateTemplateRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.Category).IsInEnum();
    }
}

public interface ITemplateService
{
    Task<IReadOnlyList<TemplateDto>> GetAllAsync(CancellationToken ct = default);
    /// <summary>Creates a template with one or more files.</summary>
    Task<TemplateDto> CreateAsync(string? title, string? description, ProjectDocumentCategory category, IReadOnlyList<TemplateUpload> files,
        CancellationToken ct = default);
    Task<TemplateDto> UpdateAsync(int id, UpdateTemplateRequest request, CancellationToken ct = default);
    /// <summary>Adds files to the template and keeps the ones it has.</summary>
    Task<TemplateDto> AddFilesAsync(int id, IReadOnlyList<TemplateUpload> files, CancellationToken ct = default);
    /// <summary>Removes one file; a template keeps at least one (delete the template instead).</summary>
    Task<TemplateDto> DeleteFileAsync(int id, int fileId, CancellationToken ct = default);
    Task<(CompanyTemplateFile File, Stream Content)> OpenFileAsync(int id, int fileId, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}

/// <summary>The company's template library: every employee can download; people with templates.manage upload, edit and delete.</summary>
public class TemplateService(
    IApplicationDbContext db,
    ICurrentUser currentUser,
    IFileStorage storage,
    IAuditService audit) : ITemplateService
{
    public const int MaxTemplates = 1000;
    public const int MaxFilesPerTemplate = 20;

    public async Task<IReadOnlyList<TemplateDto>> GetAllAsync(CancellationToken ct = default)
    {
        var rows = await db.CompanyTemplates.AsNoTracking().OrderByDescending(t => t.UpdatedAt)
            .Select(t => new
            {
                t.Id, t.Title, t.Description, t.Category, t.UploadedByUserId, t.UploadedBy.FullName, t.CreatedAt, t.UpdatedAt,
                Files = t.Files.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id)
                    .Select(f => new { f.Id, f.FileName, f.ContentType, f.SizeBytes, f.UploadedByUserId, f.UploadedBy.FullName, f.CreatedAt }).ToList(),
            })
            .ToListAsync(ct);
        return rows.OrderBy(t => ProjectDocumentCategories.Rank(t.Category)).ThenBy(t => t.Title)
            .Select(t => new TemplateDto(t.Id, t.Title, t.Description, t.Category,
                t.Files.Select(f => new TemplateFileDto(f.Id, f.FileName, f.ContentType, f.SizeBytes, AttachmentRules.KindOfStored(f.FileName, f.ContentType),
                    f.UploadedByUserId, f.FullName, f.CreatedAt)).ToList(),
                t.Files.Sum(f => f.SizeBytes), t.UploadedByUserId, t.FullName, t.CreatedAt, t.UpdatedAt)).ToList();
    }

    public async Task<TemplateDto> CreateAsync(string? title, string? description, ProjectDocumentCategory category,
        IReadOnlyList<TemplateUpload> files, CancellationToken ct = default)
    {
        EnsureCanManage();
        if (!Enum.IsDefined(category)) throw new BadRequestException("Unknown template category.");
        if (title?.Length > 200) throw new BadRequestException("The title is too long (200 characters at most).");
        if (description?.Length > 1000) throw new BadRequestException("The description is too long (1000 characters at most).");
        if (files.Count == 0) throw new BadRequestException("No file was uploaded.");
        if (files.Count > MaxFilesPerTemplate) throw new BadRequestException($"A template can hold {MaxFilesPerTemplate} files at most.");
        if (await db.CompanyTemplates.CountAsync(ct) >= MaxTemplates) throw new BadRequestException($"The library is full ({MaxTemplates} templates).");

        var stored = await StoreAsync(files, ct);
        var userId = currentUser.UserId!.Value;
        var template = new CompanyTemplate
        {
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(stored[0].SafeName) : title.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(), Category = category,
            UploadedByUserId = userId,
            Files = stored.Select(f => NewFile(f, userId)).ToList(),
        };
        db.CompanyTemplates.Add(template);
        try { await db.SaveChangesAsync(ct); }
        catch { DeleteStored(stored); throw; }
        audit.Log("Upload", nameof(CompanyTemplate), template.Id,
            newValues: new { template.Title, Category = category.ToString(), Files = stored.Select(f => f.SafeName).ToArray() });
        await db.SaveChangesAsync(ct);
        return await GetAsync(template.Id, ct);
    }

    public async Task<TemplateDto> UpdateAsync(int id, UpdateTemplateRequest r, CancellationToken ct = default)
    {
        EnsureCanManage();
        var template = await db.CompanyTemplates.FindAsync([id], ct) ?? throw new NotFoundException("Template", id);
        template.Title = r.Title.Trim();
        template.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
        template.Category = r.Category;
        audit.Log("Update", nameof(CompanyTemplate), id, newValues: r);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<TemplateDto> AddFilesAsync(int id, IReadOnlyList<TemplateUpload> files, CancellationToken ct = default)
    {
        EnsureCanManage();
        var template = await db.CompanyTemplates.FindAsync([id], ct) ?? throw new NotFoundException("Template", id);
        if (files.Count == 0) throw new BadRequestException("No file was uploaded.");
        var existing = await db.CompanyTemplateFiles.CountAsync(f => f.TemplateId == id, ct);
        if (existing + files.Count > MaxFilesPerTemplate)
            throw new BadRequestException($"A template can hold {MaxFilesPerTemplate} files at most (it has {existing}).");

        var stored = await StoreAsync(files, ct);
        var userId = currentUser.UserId!.Value;
        foreach (var f in stored) template.Files.Add(NewFile(f, userId));
        template.UpdatedAt = DateTime.UtcNow; // the library is sorted by last change
        audit.Log("AddFiles", nameof(CompanyTemplate), id, newValues: new { Files = stored.Select(f => f.SafeName).ToArray() });
        try { await db.SaveChangesAsync(ct); }
        catch { DeleteStored(stored); throw; }
        return await GetAsync(id, ct);
    }

    public async Task<TemplateDto> DeleteFileAsync(int id, int fileId, CancellationToken ct = default)
    {
        EnsureCanManage();
        var template = await db.CompanyTemplates.FindAsync([id], ct) ?? throw new NotFoundException("Template", id);
        var file = await db.CompanyTemplateFiles.FirstOrDefaultAsync(f => f.Id == fileId && f.TemplateId == id, ct)
                   ?? throw new NotFoundException("Template file", fileId);
        if (await db.CompanyTemplateFiles.CountAsync(f => f.TemplateId == id, ct) <= 1)
            throw new BadRequestException("A template needs at least one file. Delete the template instead.");
        db.CompanyTemplateFiles.Remove(file);
        template.UpdatedAt = DateTime.UtcNow;
        audit.Log("DeleteFile", nameof(CompanyTemplate), id, new { file.FileName });
        await db.SaveChangesAsync(ct);
        storage.Delete(file.StoredFileName);
        return await GetAsync(id, ct);
    }

    public async Task<(CompanyTemplateFile File, Stream Content)> OpenFileAsync(int id, int fileId, CancellationToken ct = default)
    {
        var file = await db.CompanyTemplateFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId && f.TemplateId == id, ct)
                   ?? throw new NotFoundException("Template file", fileId);
        return (file, storage.OpenRead(file.StoredFileName));
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        EnsureCanManage();
        var template = await db.CompanyTemplates.Include(t => t.Files).FirstOrDefaultAsync(t => t.Id == id, ct)
                       ?? throw new NotFoundException("Template", id);
        var storedNames = template.Files.Select(f => f.StoredFileName).ToList();
        db.CompanyTemplates.Remove(template); // the files' rows cascade
        audit.Log("Delete", nameof(CompanyTemplate), id, new { template.Title, Files = template.Files.Select(f => f.FileName).ToArray() });
        await db.SaveChangesAsync(ct);
        foreach (var name in storedNames) storage.Delete(name);
    }

    private sealed record StoredUpload(string SafeName, string StoredName, string ContentType, long Size);

    /// <summary>Checks every file first (nothing is written if one is rejected), then stores them; undoes the stored ones on failure.</summary>
    private async Task<List<StoredUpload>> StoreAsync(IReadOnlyList<TemplateUpload> files, CancellationToken ct)
    {
        var checkedFiles = new List<(CheckedUpload File, long Size)>();
        foreach (var f in files)
        {
            try { checkedFiles.Add((await UploadedFile.CheckAsync(f.FileName, f.ContentType, f.Size, f.Content, ct), f.Size)); }
            catch (BadRequestException e) { throw new BadRequestException($"{Path.GetFileName(f.FileName)}: {e.Message}"); }
        }
        var stored = new List<StoredUpload>();
        try
        {
            foreach (var (file, size) in checkedFiles)
                stored.Add(new StoredUpload(file.SafeName, await storage.SaveAsync(file.Content, file.Extension, ct), file.ContentType, size));
        }
        catch { DeleteStored(stored); throw; }
        return stored;
    }

    private void DeleteStored(IEnumerable<StoredUpload> stored)
    {
        foreach (var s in stored) storage.Delete(s.StoredName);
    }

    private static CompanyTemplateFile NewFile(StoredUpload f, int userId) => new()
    {
        FileName = f.SafeName, StoredFileName = f.StoredName, ContentType = f.ContentType, SizeBytes = f.Size, UploadedByUserId = userId,
    };

    private async Task<TemplateDto> GetAsync(int id, CancellationToken ct) =>
        (await GetAllAsync(ct)).FirstOrDefault(t => t.Id == id) ?? throw new NotFoundException("Template", id);

    private void EnsureCanManage()
    {
        if (!currentUser.HasPermission(Permissions.TemplatesManage)) throw new ForbiddenException("You cannot manage templates.");
    }
}
