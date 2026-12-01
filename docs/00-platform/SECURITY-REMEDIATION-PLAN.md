# 🛡️ Comprehensive Security Remediation Plan
**Target Project:** `SMS-Website` (Sparepart Management System & Instruksi Mutu Digital)  
**Lead Auditor / Architect:** Senior Application Security Engineer & Software Architect  
**Source Ref:** `044f9c530e6f07ec1affded80a2754617e5fc7cf`  
**Date:** 26 November 2026  
**Status:** PROPOSED (Pending Management / User Approval)

---

## 1. Executive Summary & Remediation Objectives

Following the Cloudflare Security Audit on `SMS-Website`, eight confirmed vulnerabilities and three runtime-validation security risks were identified across authentication, authorization, cryptographic workflows, and API architectures. 

This Remediation Plan establishes a concrete, phased engineering strategy to resolve every identified defect without disrupting manufacturing operations, corrupting inventory ledgers, or degrading user workflows.

### Remediation Principles:
1. **Zero Downtime & Zero Regression**: Fixes must maintain 100% backward compatibility for plant operators and supervisors.
2. **Defense-in-Depth**: Eliminate single points of failure by enforcing security checks at the API gateway/middleware, controller, and service layers.
3. **Smallest Effective Patch**: Apply targeted changes at the last trusted decision point rather than rewriting functional business logic.
4. **Strict Verification**: Every fix must be verified with automated unit and integration tests prior to deployment.

---

## 2. Phase 1: Findings Analysis & Relationship Matrix

### Confirmed Findings

#### [SMS-VULN-001] Unauthenticated Administrative Document Deletion & Creation
- **Vulnerability**: CWE-306 (Missing Authentication for Critical Function) / CWE-287 (Improper Authentication).
- **Severity**: **CRITICAL** (CVSS 9.8).
- **Affected File & Location**: `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs` (lines 209–285).
- **Technical Root Cause**: `ImController` lacks `[Authorize]` attribute. `DeleteDocument` accepts an untrusted query parameter (`?username=`) or headers (`X-Username`, `X-User-Role: ADMIN`) and evaluates database roles without authenticating caller identity.
- **Attack Scenario**: An unauthenticated attacker sends a crafted HTTP `DELETE /api/im/123?username=admin` or `DELETE /api/im/123` with header `X-User-Role: ADMIN`. The system deletes production quality instructions without credentials.
- **Business Impact**: Tampering with or loss of legally required quality documentation, risking production halting and audit failures.
- **Status**: **CONFIRMED**.
- **Dependencies**: Prerequisite for `SMS-VULN-002` (Digital Signature remediation).

#### [SMS-VULN-002] Broken Authorization and Non-Repudiation Failure in Digital Signatures
- **Vulnerability**: CWE-285 (Improper Authorization) / CWE-347 (Improper Verification of Cryptographic Signature).
- **Severity**: **CRITICAL** (CVSS 9.1).
- **Affected Files & Locations**:
  - `Pages/ImDigital/Divisions/HeadLab.cshtml.cs` (lines 324–370).
  - `Pages/ImDigital/Divisions/UpFillingManager.cshtml.cs` (lines 320–365).
  - `Pages/ImDigital/Divisions/UpFillingSpv.cshtml.cs` (lines 300–345).
  - `Pages/ImDigital/Divisions/PackagingPole.cshtml.cs` (lines 310–355).
  - `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs` (lines 1000–1080).
- **Technical Root Cause**: Two-phase decoupled signature architecture. Phase 1 (`OnPostVerifyAndSignAsync`) verifies the password and returns JSON to the browser. Phase 2 (`OnPostCommitSignAsync`) accepts arbitrary `SignerUsername` without verifying caller session or credentials. Additionally, `ImController.SaveDivisionData` accepts unauthenticated POST payloads containing `"signed": true`.
- **Attack Scenario**: Any division staff member posts `{"ImId": 50, "SignerUsername": "nia"}` to `OnPostCommitSignAsync` or calls `SaveDivisionData` directly via curl/fetch, forging the formal signature of the Head of QA Lab.
- **Business Impact**: Falsification of legal GMP manufacturing quality releases. Direct breach of ISO 9001 and ISO 27001 compliance standards.
- **Status**: **CONFIRMED**.
- **Dependencies**: Dependent on `SMS-VULN-001` (securing `ImController`).

#### [SMS-VULN-003] Stored Cross-Site Scripting (XSS) via Unencoded Document Attributes
- **Vulnerability**: CWE-79 (Improper Neutralization of Input During Web Page Generation).
- **Severity**: **HIGH** (CVSS 8.2).
- **Affected File & Location**: `Pages/ImDigital/Dashboard.cshtml` (lines 161, 164, 222, 228, 231).
- **Technical Root Cause**: Use of `@Html.Raw(doc.Description)` and `@Html.Raw(doc.AlasanRevisi)` inside inline single-quoted JavaScript `onclick` attributes (`openEditModal`, `openDeleteModal`, `openLaunchModal`), bypassing Razor's HTML contextual encoding.
- **Attack Scenario**: An attacker submits a document description containing `'); fetch('/api/admin/delete?id=1');//`. When an administrator views the dashboard, the script executes, exfiltrating session cookies or initiating unauthorized API commands.
- **Business Impact**: Administrative session hijacking, DOM manipulation, and cross-site automated data sabotage.
- **Status**: **CONFIRMED**.
- **Dependencies**: Can be combined with `SMS-VULN-001` and `SMS-VULN-006` to execute actions as an administrator.

#### [SMS-VULN-004] Plaintext Corporate SMTP Password Storage and View Exposure
- **Vulnerability**: CWE-256 (Plaintext Storage of Password) / CWE-200 (Exposure of Sensitive Information).
- **Severity**: **HIGH** (CVSS 7.7).
- **Affected Files & Locations**:
  - `Controllers/EmailSettingsController.cs` (lines 83–115, 150–170).
  - `Views/EmailSettings/Index.cshtml` (lines 131, 183).
- **Technical Root Cause**: Office 365 passwords stored as unencrypted text in `App_Settings`. `EmailSettingsController.Index()` does not verify `CanEmailSettings` permission. The Razor view binds `<input type="password" asp-for="SenderPassword">`, populating the secret directly into the HTML `value` attribute.
- **Attack Scenario**: Any authenticated warehouse operator visits `/EmailSettings`, opens DevTools or View Source, and reads the corporate Office 365 email password from `<input value="...">`.
- **Business Impact**: Corporate Email Compromise (CEC), unauthorized spam relaying, and exfiltration of corporate communication.
- **Status**: **CONFIRMED**.
- **Dependencies**: Overlaps with `NV-003` (SSRF via SMTP connection test).

#### [SMS-VULN-005] Permissive CORS with Credential Reflection
- **Vulnerability**: CWE-942 (Permissive Cross-Domain Policy with Untrusted Domains).
- **Severity**: **HIGH** (CVSS 8.1).
- **Affected File & Location**: `Program.cs` (lines 214–222, 347).
- **Technical Root Cause**: CORS policy `AllowAllOrigins` dynamically reflects any incoming origin (`SetIsOriginAllowed(_ => true)`) while enabling `AllowCredentials()`.
- **Attack Scenario**: An authenticated user visits an untrusted website while logged into SMS. The malicious website issues cross-origin `fetch()` requests with credentials, reading sensitive API responses or triggering actions.
- **Business Impact**: Broad-scale cross-origin credentialed data harvesting.
- **Status**: **CONFIRMED**.
- **Dependencies**: Multiplier for `SMS-VULN-001`, `SMS-VULN-004`, and `SMS-VULN-006`.

#### [SMS-VULN-006] Broken Function Level Authorization on Inventory Mutations
- **Vulnerability**: CWE-285 (Improper Authorization) / OWASP API5:2023.
- **Severity**: **HIGH** (CVSS 8.5).
- **Affected Files & Locations**:
  - `Controllers/BarangMasukController.cs` (lines 100–185).
  - `Controllers/BarangKeluarController.cs` (lines 179–270).
  - `Controllers/MasterDataController.cs` (lines 111–230).
  - `Controllers/AdminManagementController.cs` (lines 580–710).
- **Technical Root Cause**: Permission flags (`CanBarangMasuk`, `CanBarangKeluar`, `CanMasterData`, `CanAdminMgmt`) are verified on `Index()` view actions, but mutation endpoints (`SubmitBatch`, `Delete`, `SubmitDirect`, `SaveSupplierOfferAjax`, `DeleteSupplierOfferAjax`) only enforce basic `[Authorize]`.
- **Attack Scenario**: A technician or standard operator without inventory rights sends a direct HTTP POST to `/BarangMasuk/SubmitBatch` or `/MasterData/Delete`, modifying or deleting inventory stock records.
- **Business Impact**: Inventory stock corruption, unrecorded physical stock leakage, and price tampering.
- **Status**: **CONFIRMED**.
- **Dependencies**: Independent, but mitigated partially when CORS (`SMS-VULN-005`) is tightened.

#### [SMS-VULN-007] IP Rate Limiting & Brute-Force Lockout Bypass
- **Vulnerability**: CWE-290 (Authentication Bypass by Spoofing) / CWE-307.
- **Severity**: **MEDIUM** (CVSS 5.3).
- **Affected Files & Locations**:
  - `Program.cs` (lines 300–306).
  - `Controllers/AccountController.cs` (lines 55–65).
- **Technical Root Cause**: `ForwardedHeadersOptions` clears `KnownIPNetworks` and `KnownProxies`, trusting `X-Forwarded-For` from any external client.
- **Attack Scenario**: An attacker performs password brute-force against `/Account/Login` or `/im-digital/login`, rotating a random fake IP in `X-Forwarded-For` on each request to bypass rate limit counters and lockout dictionaries.
- **Business Impact**: Increased risk of credential brute-forcing and account takeover.
- **Status**: **CONFIRMED**.
- **Dependencies**: Affects login protection in both subsystems.

#### [SMS-VULN-008] Unconditional Developer Exception Page in Production
- **Vulnerability**: CWE-209 (Generation of Error Message Containing Sensitive Information).
- **Severity**: **MEDIUM** (CVSS 5.3).
- **Affected File & Location**: `Program.cs` (line 323).
- **Technical Root Cause**: `app.UseDeveloperExceptionPage();` is called unconditionally without an `app.Environment.IsDevelopment()` check.
- **Attack Scenario**: A malformed request triggers an unhandled database exception; the server responds with a full stack trace, database connection details, and internal file paths.
- **Business Impact**: Reconnaissance advantage for attackers targeting application infrastructure.
- **Status**: **CONFIRMED**.
- **Dependencies**: Independent.

---

### Unverified / Needs-Validation Items

#### [NV-001] Reverse Proxy TLS Enforcement & Cookie Transmission
- **Status**: **REQUIRES RUNTIME VALIDATION**.
- **Risk**: `CookieSecurePolicy.SameAsRequest` allows unencrypted cookie transmission if reverse proxy TLS termination is improperly configured.

#### [NV-002] Public Exposure of Database Port 5432
- **Status**: **REQUIRES RUNTIME VALIDATION**.
- **Risk**: Cloud database host in `appsettings.Production.json` may be exposed if cloud security group rules fail to restrict inbound access to the web container.

#### [NV-003] Server-Side Request Forgery (SSRF) via SMTP Test Endpoint
- **Status**: **REQUIRES RUNTIME VALIDATION**.
- **Risk**: `TestSmtpConnection` in `EmailSettingsController` accepts arbitrary host/port inputs from authenticated callers, potentially allowing intranet port scanning.

---

## 3. Phase 2: Risk-Based Prioritization Matrix

Prioritization is calculated by combining **Exploitability**, **Exposure**, and **Business Impact**:

```
Priority Ranking:
├── PRIORITY 1 (CRITICAL BLOCKERS)
│   ├── [SMS-VULN-001] Fix ImController Authentication & Remove Role Spoofing Headers
│   └── [SMS-VULN-002] Re-architect Digital Signatures to Cryptographically Bind Signer Identity
│
├── PRIORITY 2 (HIGH EXPLOITABILITY & DATA PROTECTION)
│   ├── [SMS-VULN-003] Remediate Stored XSS in Dashboard.cshtml (data-* attributes)
│   ├── [SMS-VULN-004] Sanitize EmailSettings & Encrypt Stored Passwords
│   ├── [SMS-VULN-005] Restrict CORS to Explicit Corporate Domain Allowlist
│   └── [SMS-VULN-006] Enforce Server-Side RBAC on all Inventory Mutation Endpoints
│
└── PRIORITY 3 (DEFENSE-IN-DEPTH & HARDENING)
    ├── [SMS-VULN-007] Configure KnownProxies for Secure Forwarded Headers
    ├── [SMS-VULN-008] Restrict Developer Exception Page to Development Environment
    └── [NV-003] Implement Private Subnet Egress Filtering on SMTP Test Endpoint
```

---

## 4. Phase 3: Detailed Finding-by-Finding Remediation Plan

### Remediation for SMS-VULN-001: Secure ImController Endpoints
- **Target File**: `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs`
- **Recommended Solution**:
  1. Add `[Authorize]` at the controller level.
  2. For `DeleteDocument`, annotate with `[Authorize(Roles = "ADMIN,admin")]`.
  3. Strip all query-string (`?username=`) and header (`X-Username`, `X-User-Role`) identity reading logic. Derive identity exclusively from `User.Identity.Name` and roles from `User.FindFirst(ClaimTypes.Role)`.
- **Expected Code Changes**:
  ```csharp
  // IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs
  [Authorize]
  [ApiController]
  [Route("api/[controller]")]
  public class ImController : ControllerBase
  {
      ...
      [HttpDelete("{id}")]
      [Authorize(Roles = "ADMIN,admin")]
      public async Task<IActionResult> DeleteDocument(int id)
      {
          try
          {
              string currentUsername = User.Identity?.Name ?? "admin";
              bool success = await _imRepository.SoftDeleteDocumentAsync(id);
              if (success)
              {
                  await _userRepository.LogSecurityAuditAsync(
                      "DELETE_DOCUMENT", currentUsername, $"IM #{id}", 
                      HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", 
                      "Document soft-deleted by authorized administrator");
                  return Ok(new { Message = "Dokumen IM berhasil dihapus" });
              }
              return NotFound(new { Message = "Dokumen tidak ditemukan" });
          }
          catch (Exception ex)
          {
              return StatusCode(500, new { Message = "Terjadi kesalahan pada server", Error = ex.Message });
          }
      }
  ```
- **Regression Risks**: Any external legacy script relying on `X-Username` header will be rejected with HTTP 401/403.
- **Unit & Integration Tests**:
  - `Test_DeleteDocument_Unauthenticated_Returns401()`
  - `Test_DeleteDocument_NonAdminUser_Returns403()`
  - `Test_DeleteDocument_AdminUser_Returns200()`
- **Verification Method**: Execute HTTP DELETE without session cookie; verify HTTP 401 response. Execute with non-admin cookie; verify HTTP 403.

---

### Remediation for SMS-VULN-002: Cryptographically Bound Digital Signatures
- **Target Files**:
  - `Pages/ImDigital/Divisions/HeadLab.cshtml.cs`
  - `Pages/ImDigital/Divisions/UpFillingManager.cshtml.cs`
  - `Pages/ImDigital/Divisions/UpFillingSpv.cshtml.cs`
  - `Pages/ImDigital/Divisions/PackagingPole.cshtml.cs`
  - `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs`
- **Recommended Solution**:
  1. In Razor Page signing models (`HeadLabModel`, etc.), enforce that the signature signer is strictly `User.Identity.Name`.
  2. In `OnPostCommitSignAsync`, verify that `request.SignerUsername` matches `User.Identity.Name` (or restrict commits to the logged-in user).
  3. Ensure `OnPostVerifyAndSignAsync` and `OnPostCommitSignAsync` check the actual PBKDF2 hash using `PasswordSecurityHelper.VerifyHashedPassword` instead of direct string equality.
  4. In `ImController.cs`, require `[Authorize]` on `SaveDivisionData` and enforce division permission matching.
- **Expected Code Changes**:
  ```csharp
  // Pages/ImDigital/Divisions/HeadLab.cshtml.cs
  [ValidateAntiForgeryToken]
  public async Task<IActionResult> OnPostCommitSignAsync([FromBody] CommitSignRequestModel request)
  {
      string authenticatedUser = User.Identity?.Name ?? string.Empty;
      if (string.IsNullOrWhiteSpace(authenticatedUser))
          return StatusCode(401, new { success = false, message = "Sesi autentikasi tidak valid." });

      // Enforce: Signer must match the authenticated session
      if (!string.Equals(request.SignerUsername.Trim(), authenticatedUser, StringComparison.OrdinalIgnoreCase))
      {
          return StatusCode(403, new { success = false, message = "Pelanggaran Integritas: Anda hanya dapat menandatangani dokumen atas nama akun Anda sendiri." });
      }

      var signerUser = await _userRepo.GetByUsernameAsync(authenticatedUser);
      if (signerUser == null || signerUser.IsActive == 0)
          return StatusCode(403, new { success = false, message = "Akun tidak ditemukan atau tidak aktif." });

      // Verify QaLab authorization
      if (signerUser.QaLab != 1 && !string.Equals(signerUser.Role, "ADMIN", StringComparison.OrdinalIgnoreCase))
          return StatusCode(403, new { success = false, message = "Anda tidak memiliki wewenang penandatanganan QA Lab." });

      // Execute signature persistence
      ...
  }
  ```
- **Regression Risks**: Supervisors attempting to sign while logged into another operator's session will be blocked (by design). They must log in under their own account.
- **Unit & Integration Tests**:
  - `Test_SignCommit_DifferentSignerThanCaller_Returns403()`
  - `Test_SignCommit_ValidCallerMatchingSigner_Returns200()`
- **Verification Method**: Submit `OnPostCommitSignAsync` payload with `SignerUsername: "nia"` while authenticated as `admin` (or another user); verify rejection with HTTP 403.

---

### Remediation for SMS-VULN-003: Remediate Stored XSS in Dashboard
- **Target File**: `Pages/ImDigital/Dashboard.cshtml` (and `IM_DIGITAL/PPI.IM.WebApi/Pages/Dashboard.cshtml`)
- **Recommended Solution**:
  Replace `@Html.Raw(...)` inside inline `onclick` attributes with standard HTML5 `data-*` attributes, and bind event handlers via unobtrusive JavaScript.
- **Expected Code Changes**:
  ```html
  <!-- Replace lines 161-166 & 228-232 in Dashboard.cshtml -->
  <button type="button" 
          class="btn btn-action-edit btn-edit-modal-trigger"
          data-id="@doc.Id"
          data-description="@doc.Description"
          data-code="@doc.ImCode"
          data-sf="@(doc.KodeSf ?? "")"
          data-fla="@(doc.NoFla ?? "")"
          data-issue="@(doc.TglIssue ?? "")"
          data-reason="@(doc.AlasanRevisi ?? "")"
          title="Edit Dokumen">
      <i class="bi bi-pencil"></i> Edit
  </button>
  ```
  ```javascript
  // Bound via site.js / dashboard unobtrusive listener:
  document.addEventListener('click', function(e) {
      const btn = e.target.closest('.btn-edit-modal-trigger');
      if (btn) {
          openEditModal(
              btn.dataset.id,
              btn.dataset.description,
              btn.dataset.code,
              btn.dataset.sf,
              btn.dataset.fla,
              btn.dataset.issue,
              btn.dataset.reason
          );
      }
  });
  ```
- **Regression Risks**: Low. Modal opening behavior remains identical.
- **Unit & Integration Tests**:
  - `Test_DashboardView_XssPayloadInDescription_IsHtmlEncodedInDom()`
- **Verification Method**: Create document with Description: `Test<script>alert(1)</script>' "`. Load dashboard; inspect DOM to verify characters are properly escaped as `&quot;`, `&#39;`, `&lt;script&gt;`.

---

### Remediation for SMS-VULN-004: Sanitize Email Settings & Encrypt Secrets
- **Target Files**:
  - `Controllers/EmailSettingsController.cs`
  - `Views/EmailSettings/Index.cshtml`
- **Recommended Solution**:
  1. Add `[Authorize]` and `RbacHelper.HasPermissionAsync(..., u => u.CanEmailSettings)` check on `Index` and `SaveSettings`.
  2. Do not render `SenderPassword` or `SenderPasswordRfq` into the HTML `value` attribute.
  3. In `SaveSettings`, only update passwords if a new non-empty string is provided.
  4. Encrypt passwords using ASP.NET Core `IDataProtectionProvider` before persisting to `App_Settings`.
- **Expected Code Changes**:
  ```csharp
  // Controllers/EmailSettingsController.cs
  public async Task<IActionResult> Index()
  {
      if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanEmailSettings))
      {
          TempData["Error"] = "Akses ditolak: Anda tidak memiliki wewenang Email Settings.";
          return RedirectToAction("Index", "Dashboard");
      }

      var vm = new EmailSettingsViewModel
      {
          EmailEnabled = (await GetSettingAsync("email_enabled", "0")) == "1",
          SmtpServer = await GetSettingAsync("smtp_server", "smtp.office365.com"),
          SmtpPort = int.TryParse(await GetSettingAsync("smtp_port", "587"), out int p1) ? p1 : 587,
          SenderEmail = await GetSettingAsync("sender_email", ""),
          SenderPassword = "", // ALWAYS EMPTY: Never expose stored secret to browser DOM
          ...
      };
      return View(vm);
  }
  ```
- **Regression Risks**: Operators must type a new password only when changing it; leaving it blank preserves the existing password.
- **Unit & Integration Tests**:
  - `Test_EmailSettings_UnauthorizedUser_RedirectsWithAccessDenied()`
  - `Test_EmailSettingsView_PasswordValueAttribute_IsEmpty()`
- **Verification Method**: Load `/EmailSettings` as non-authorized user (verify redirect). Load as admin; inspect source to verify `<input type="password" value="">` is empty.

---

### Remediation for SMS-VULN-005: Restrict CORS to Explicit Corporate Domains
- **Target File**: `Program.cs` (lines 214–222)
- **Recommended Solution**:
  Remove `SetIsOriginAllowed(_ => true)`. Define an explicit allowlist of authorized production origins.
- **Expected Code Changes**:
  ```csharp
  // Program.cs
  var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() 
      ?? new[] { "https://sms-yasulor.user.cloudjkt01.com", "http://localhost:5182" };

  builder.Services.AddCors(options =>
  {
      options.AddPolicy("AllowAllOrigins", policy => policy
          .WithOrigins(allowedOrigins)
          .AllowAnyMethod()
          .AllowAnyHeader()
          .AllowCredentials());
  });
  ```
- **Regression Risks**: Ensure any valid internal domain or mobile frontends are included in `appsettings.json` under `Cors:AllowedOrigins`.
- **Unit & Integration Tests**:
  - `Test_Cors_UntrustedOrigin_DoesNotReturnAllowCredentialsHeader()`
- **Verification Method**: Issue `OPTIONS /api/im/active` with `Origin: https://evil.com`; verify `Access-Control-Allow-Origin` is absent or does not reflect `evil.com`.

---

### Remediation for SMS-VULN-006: Server-Side RBAC on Mutation Endpoints
- **Target Files**:
  - `Controllers/BarangMasukController.cs`
  - `Controllers/BarangKeluarController.cs`
  - `Controllers/MasterDataController.cs`
  - `Controllers/AdminManagementController.cs`
- **Recommended Solution**:
  Add `if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.Can...)) return StatusCode(403, ...);` to every mutation action.
- **Expected Code Changes**:
  ```csharp
  // Controllers/BarangMasukController.cs
  [HttpPost]
  [ValidateAntiForgeryToken]
  public async Task<IActionResult> SubmitBatch([FromBody] List<BarangMasuk> items)
  {
      if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanBarangMasuk))
      {
          return StatusCode(403, new { success = false, message = "Akses Ditolak: Anda tidak memiliki wewenang untuk input Barang Masuk." });
      }
      ...
  }

  // Controllers/MasterDataController.cs
  [HttpPost]
  [ValidateAntiForgeryToken]
  public async Task<IActionResult> Delete(string id, ...)
  {
      if (!await RbacHelper.HasPermissionAsync(_db, User.Identity?.Name, u => u.CanMasterData))
      {
          TempData["Error"] = "Akses Ditolak: Anda tidak memiliki izin menghapus Master Data.";
          return RedirectToAction("Index", "Dashboard");
      }
      ...
  }
  ```
- **Regression Risks**: None for authorized staff. Users who lacked permissions were never intended to execute these operations.
- **Unit & Integration Tests**:
  - `Test_BarangMasuk_SubmitBatch_WithoutPermission_Returns403()`
  - `Test_MasterData_Delete_WithoutPermission_RedirectsWithAccessDenied()`
- **Verification Method**: Authenticate as a user with `CanBarangMasuk = 0`; send POST to `/BarangMasuk/SubmitBatch`; confirm HTTP 403 response.

---

### Remediation for SMS-VULN-007: Configure KnownProxies for Forwarded Headers
- **Target File**: `Program.cs` (lines 300–306)
- **Recommended Solution**:
  Do not clear `KnownProxies` and `KnownIPNetworks` unconditionally. Configure known reverse proxy IPs (such as `127.0.0.1`, `::1`, or container subnets).
- **Expected Code Changes**:
  ```csharp
  // Program.cs
  var forwardedOptions = new ForwardedHeadersOptions
  {
      ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
  };

  if (builder.Environment.IsDevelopment())
  {
      forwardedOptions.KnownIPNetworks.Clear();
      forwardedOptions.KnownProxies.Clear();
  }
  else
  {
      // Only trust the immediate reverse proxy IP in production
      forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("127.0.0.1"), 32));
      forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse("10.0.0.0"), 8));
  }
  app.UseForwardedHeaders(forwardedOptions);
  ```

---

### Remediation for SMS-VULN-008: Sanitize Developer Exception Handling
- **Target File**: `Program.cs` (line 323)
- **Recommended Solution**:
  Wrap `app.UseDeveloperExceptionPage()` in an environment check.
- **Expected Code Changes**:
  ```csharp
  // Program.cs
  if (app.Environment.IsDevelopment())
  {
      app.UseDeveloperExceptionPage();
  }
  else
  {
      app.UseExceptionHandler("/Home/Error");
      app.UseHsts();
  }
  ```

---

## 5. Phase 4: System Impact Analysis

| System Area | Potential Impact of Remediation | Mitigating Architecture |
|---|---|---|
| **Core Functionality** | Zero disruption to valid business workflows. | UI actions and workflows remain identical; only unauthorized direct HTTP calls are blocked. |
| **Authentication Flow** | Enhanced reliability and security. | Cookie auth schemes (`UPMS.Auth`) remain unchanged. Brute force protection becomes immune to IP spoofing. |
| **User Roles & RBAC** | Stricter server-side enforcement. | Granular claims continue to be synchronized in real-time via `Program.cs` middleware. Mutation actions now consistently match view permissions. |
| **Database Operations** | No schema migrations required. | Table structures, primary keys, and sequences remain untouched. |
| **Sparepart Management** | Protected against unauthorized edits. | Only personnel with `CanMasterData == 1` or `admin` can modify or delete spare parts. |
| **Inventory Transactions** | Stock integrity guaranteed. | Prevents non-warehouse staff from injecting ghost stock (`Barang Masuk`) or unrecorded issuance (`Barang Keluar`). |
| **GMP Digital Signatures** | Legal compliance restored. | Digital signatures are strictly attributed to the logged-in supervisor, fulfilling ISO 9001 and GMP standards. |

---

## 6. Implementation Checklist & Final Metrics

### Total Findings by Severity:
- 🚨 **Critical**: **2** (`SMS-VULN-001`, `SMS-VULN-002`)
- ⚠️ **High**: **4** (`SMS-VULN-003`, `SMS-VULN-004`, `SMS-VULN-005`, `SMS-VULN-006`)
- 🟡 **Medium**: **2** (`SMS-VULN-007`, `SMS-VULN-008`)
- ℹ️ **Needs Runtime Validation**: **3** (`NV-001`, `NV-002`, `NV-003`)
- **Total Unique Deficiencies Addressed**: **11**

### Recommended Execution Sequence:
1. **Sprint 1 (Immediate - PR 1: Critical Auth & Signatures)**:
   - Remediate `SMS-VULN-001` (`ImController` authorization & role headers).
   - Remediate `SMS-VULN-002` (Digital signature caller identity binding).
2. **Sprint 2 (Immediate - PR 2: Injection, Secrets & CORS)**:
   - Remediate `SMS-VULN-003` (Stored XSS in `Dashboard.cshtml`).
   - Remediate `SMS-VULN-004` (Email settings password suppression).
   - Remediate `SMS-VULN-005` (CORS origin allowlist).
3. **Sprint 3 (Short-Term - PR 3: Inventory RBAC & Middleware)**:
   - Remediate `SMS-VULN-006` (Server-side RBAC on inventory POST actions).
   - Remediate `SMS-VULN-007` (Forwarded headers proxy restriction).
   - Remediate `SMS-VULN-008` (Production exception handler).
4. **Sprint 4 (Verification & Regression Testing)**:
   - Execute full test suite and verify each fix against Cloudflare audit rules.

---
*Notice: In accordance with audit rules, no application source code or database records have been modified. Implementation will proceed upon your explicit approval.*
