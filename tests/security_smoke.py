"""Read-only local smoke checks; only authentication cookies are changed.

Run after start_all.ps1 with SMTP dry-run enabled. Uses the Development demo account.
Never point this script at production or print response bodies containing student data.
"""
import requests

BASE = "http://127.0.0.1:5184"
session = requests.Session()


def check(condition, label):
    assert condition, label
    print("PASS", label)


login = session.get(BASE + "/Account/Login", timeout=30)
check(login.status_code == 200, "Razor login renders")
check(login.headers.get("X-Content-Type-Options") == "nosniff", "security response headers")
check("Mật khẩu: 123456" not in login.text and "data-pass=" not in login.text, "demo credential hints removed")
me = session.get(BASE + "/api/portal/me", timeout=30)
check(me.json() == {"isAuthenticated": False}, "anonymous profile does not enumerate accounts")
blocked = session.post(BASE + "/api/portal/login", json={"username": "admin", "password": "123456"}, timeout=30)
check(blocked.status_code == 400, "API login rejects missing CSRF token")
csrf = session.get(BASE + "/api/portal/csrf", timeout=30).json()["token"]
result = session.post(BASE + "/api/portal/login", headers={"RequestVerificationToken": csrf}, json={"username": "admin", "password": "123456"}, timeout=30)
check(result.status_code == 200, "Development login with CSRF succeeds")
me = session.get(BASE + "/api/portal/me", timeout=30)
check(me.json().get("isAuthenticated") and me.json().get("role") == "Admin", "session survives credential-version validation")
for path in ("/", "/Students", "/Account/Credentials", "/api/portal/dashboard"):
    response = session.get(BASE + path, timeout=60)
    check(response.status_code == 200, "authenticated page " + path)
blocked = session.post(BASE + "/api/portal/logout", timeout=30)
check(blocked.status_code == 400, "API logout rejects CSRF")
csrf = session.get(BASE + "/api/portal/csrf", timeout=30).json()["token"]
logout = session.post(BASE + "/api/portal/logout", headers={"RequestVerificationToken": csrf}, timeout=30)
check(logout.status_code == 200, "logout releases admission and session")
for path in ("/api/health", "/api/ready"):
    response = requests.get("http://127.0.0.1:8000" + path, timeout=30)
    check(response.status_code == 200, "AI " + path)
print("Local smoke checks passed; no email or mutation endpoint invoked.")
