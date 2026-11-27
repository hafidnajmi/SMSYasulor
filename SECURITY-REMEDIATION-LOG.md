# 🛡️ Security Remediation Tracking Log
**Project:** SMS-Website  
**Lead Engineer:** Senior Software Engineer & Application Security Engineer  
**Started:** 26 November 2026  
**Status:** IN PROGRESS  

---

## Remediation Progress Summary

| Finding ID | Vulnerability Summary | Severity | Priority | Status | Verification Date |
|---|---|---|---|---|---|
| **SMS-VULN-001** | Unauthenticated Administrative Document Deletion & Creation in ImController | **CRITICAL** | Priority 1 | **RESOLVED** | 2026-11-26 11:15 UTC+7 |
| **SMS-VULN-002** | Broken Authorization & Non-Repudiation in Digital Signatures | **CRITICAL** | Priority 1 | **RESOLVED** | 2026-11-26 11:15 UTC+7 |
| **SMS-VULN-003** | Stored Cross-Site Scripting (XSS) in Dashboard.cshtml | **HIGH** | Priority 2 | QUEUED | Pending |
| **SMS-VULN-004** | Plaintext Corporate SMTP Password Storage & View Exposure | **HIGH** | Priority 2 | QUEUED | Pending |
| **SMS-VULN-005** | Permissive Cross-Origin Resource Sharing (CORS) with Credential Reflection | **HIGH** | Priority 2 | QUEUED | Pending |
| **SMS-VULN-006** | Broken Function Level Authorization on Inventory Mutations | **HIGH** | Priority 2 | QUEUED | Pending |
| **SMS-VULN-007** | IP Rate Limiting & Brute-Force Lockout Bypass via Forwarded Headers | **MEDIUM** | Priority 3 | QUEUED | Pending |
| **SMS-VULN-008** | Unconditional Developer Exception Page in Production | **MEDIUM** | Priority 3 | QUEUED | Pending |

---

## Change Log & Verification Details

### Batch 1: Critical Core API & Digital Signature Security (SMS-VULN-001, SMS-VULN-002)
- **Target Vulnerabilities**: `SMS-VULN-001`, `SMS-VULN-002`.
- **Status**: **RESOLVED** (Verified with automated regression test suite).
- **Date Completed**: 26 November 2026.
- **Modified Files**:
  1. `Controllers/ImDigital/ImController.cs`
  2. `IM_DIGITAL/PPI.IM.WebApi/Controllers/ImController.cs`
  3. `Pages/ImDigital/Divisions/HeadLab.cshtml.cs`
  4. `Pages/ImDigital/Divisions/UpFillingManager.cshtml.cs`
  5. `Pages/ImDigital/Divisions/UpFillingSpv.cshtml.cs`
  6. `Pages/ImDigital/Divisions/PackagingPole.cshtml.cs`
  7. `IM_DIGITAL/PPI.IM.WebApi/Pages/Divisions/HeadLab.cshtml.cs`
  8. `IM_DIGITAL/PPI.IM.WebApi/Pages/Divisions/UpFillingManager.cshtml.cs`
  9. `IM_DIGITAL/PPI.IM.WebApi/Pages/Divisions/UpFillingSpv.cshtml.cs`
  10. `IM_DIGITAL/PPI.IM.WebApi/Pages/Divisions/PackagingPole.cshtml.cs`
  11. `Program.cs` (configured REST API paths `/api/*` to return HTTP 401/403 instead of 302 redirect).

#### Root Cause Analysis:
- **SMS-VULN-001**: `ImController` was completely unannotated with `[Authorize]`. In `DeleteDocument`, access control attempted to rely on caller-supplied parameters `?username=...` and headers `X-Username` / `X-User-Role: ADMIN`, allowing any anonymous attacker to spoof administrative authority and soft-delete documents. In `SaveDivisionData` and `DeleteDivisionData`, no division-level or role-level access checks were enforced, allowing arbitrary division data and signatures to be forged directly via REST API calls.
- **SMS-VULN-002**: Razor Page signature code-behinds (`HeadLab`, `UpFillingManager`, `UpFillingSpv`, `PackagingPole`) had a decoupled two-phase workflow (`OnPostVerifyAndSignAsync` and `OnPostCommitSignAsync`). `OnPostCommitSignAsync` accepted a raw payload `{ ImId, SignerUsername }` and persisted the signature without verifying whether the authenticated caller matched `SignerUsername`. Additionally, `OnPostVerifyAndSignAsync` contained an insecure fallback allowing arbitrary users to sign if the logged-in user entered their own password instead of the signer's password, and evaluated passwords using direct string comparison against freshly generated PBKDF2 hashes with unique salts (always failing) or plaintext passwords. Furthermore, `HeadLab` and `PackagingPole` classes lacked `[Authorize]` and `[ValidateAntiForgeryToken]`.

#### Remediations Applied:
1. **SMS-VULN-001**:
   - Added `[Authorize]` at class level to `ImController`.
   - In `DeleteDocument`: Stripped `username`, `headerUsername`, and `headerRole` parameters. Role is now derived exclusively from the authenticated `ClaimsPrincipal` (`User.IsInRole("ADMIN")` or `ClaimTypes.Role == "ADMIN"`). Unprivileged users receive HTTP 403 Forbidden.
   - In `CreateDocument` & `UpdateDocument`: Document author is bound to `User.Identity.Name`.
   - In `SaveDivisionData` & `DeleteDivisionData`: Added RBAC checks requiring either `ADMIN` role or matching `AllowedDivisions` claim. Direct forging of digital signatures via `SaveDivisionData` on signature divisions is blocked with HTTP 403.
   - In `RestoreDocument`: Enforced strict `ADMIN` role requirement.
   - In `Program.cs`: Configured cookie authentication events to return standard HTTP 401 Unauthorized / HTTP 403 Forbidden for `/api/*` requests.
2. **SMS-VULN-002**:
   - Added `[Authorize]` and `[ValidateAntiForgeryToken]` to `HeadLabModel` and `PackagingPoleModel`.
   - In `OnPostVerifyAndSignAsync`: Enforced active authenticated session (`User.Identity.IsAuthenticated == true`). Added non-repudiation and impersonation check: `if (!isAdmin && !string.Equals(loggedInUsername, request.SignerUsername?.Trim(), StringComparison.OrdinalIgnoreCase)) return StatusCode(403)`.
   - In `OnPostVerifyAndSignAsync`: Replaced flawed string comparison with `PasswordSecurityHelper.VerifyHashedPassword` (PBKDF2-HMAC-SHA256 with constant-time equality `CryptographicOperations.FixedTimeEquals`).
   - In `OnPostCommitSignAsync`: Added authenticated session check and strict caller binding check preventing any user from committing signatures under another user's identity.
   - In `OnPostDeleteSignAsync`: Enforced strict `ADMIN` role access control to prevent unauthorized signature revocation.

#### Automated Test Verification Results:
- **Build Status**: Succeeded with 0 Warnings and 0 Errors (`ROOT.dll` net10.0).
- **Test Suite Execution**:
  1. `Unauthenticated DELETE /api/im/1` -> **HTTP 401 Unauthorized** (PASS)
  2. `DELETE /api/im/1?username=admin` (Query Spoof) -> **HTTP 401 Unauthorized** (PASS)
  3. `DELETE /api/im/1` with `X-User-Role: ADMIN` (Header Spoof) -> **HTTP 401 Unauthorized** (PASS)
  4. `Unauthenticated POST /api/im` -> **HTTP 401 Unauthorized** (PASS)
  5. `Unauthenticated POST /api/im/1/division/HEAD LAB` (Direct Signature Forge) -> **HTTP 401 Unauthorized** (PASS)
  6. `Unauthenticated HEAD LAB VerifyAndSign` -> **HTTP 302 Redirect to Login** (PASS)
  7. `Unauthenticated HEAD LAB CommitSign` -> **HTTP 302 Redirect to Login** (PASS)
  8. `Unauthenticated UP FILLING MANAGER VerifyAndSign` -> **HTTP 302 Redirect to Login** (PASS)
  9. `Unauthenticated UP FILLING SPV CommitSign` -> **HTTP 302 Redirect to Login** (PASS)
  10. `Regular USER (testsec) DELETE /api/im/1` -> **HTTP 403 Forbidden** (PASS)
  11. `Regular USER direct API signature save` -> **HTTP 403 Forbidden** (PASS)
  12. `Impersonation in VerifyAndSign (caller testsec -> signer admin)` -> **HTTP 403 Forbidden** ("Pelanggaran Integritas: Anda hanya dapat menandatangani dokumen menggunakan akun Anda sendiri.") (PASS)
  13. `Impersonation in CommitSign (caller testsec -> signer admin)` -> **HTTP 403 Forbidden** ("Pelanggaran Integritas: Anda hanya dapat menyimpan tanda tangan atas nama akun Anda sendiri.") (PASS)
  14. `Wrong password signature attempt` -> **{"success": false, "message": "Password salah. Silakan coba lagi."}** (PASS)
  15. `Admin legitimate access to /api/im/active and /api/im/pending-counts` -> **HTTP 200 OK** (PASS)

- **Remaining Risks**: None for Batch 1. Core API and digital signature workflows are fully secured and verified against tampering and unauthorized access.
