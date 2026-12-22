import os

BASE_DIR = os.path.dirname(os.path.abspath(__file__))

# Network settings: bind all interfaces so LAN clients can connect
HOST = os.environ.get("CLINIC_HOST", "0.0.0.0")
PORT = int(os.environ.get("CLINIC_PORT", "9000"))

# Maximum TCP frame payload size (32 MB) for Base64 endoscopy images >= 2 MB
MAX_FRAME_BYTES = 33554432

# Local SQL Server settings (Windows Authentication)
SQL_DRIVER = os.environ.get("CLINIC_SQL_DRIVER", "ODBC Driver 18 for SQL Server")
SQL_SERVER = os.environ.get("CLINIC_SQL_SERVER", r".\SQLEXPRESS")
SQL_DB = os.environ.get("CLINIC_SQL_DB", "LabExam_DB")

_encrypt_part = "Encrypt=yes;" if "18" in SQL_DRIVER else ""
SQL_CONN_STR = (
    f"DRIVER={{{SQL_DRIVER}}};"
    f"SERVER={SQL_SERVER};"
    f"DATABASE={SQL_DB};"
    f"Trusted_Connection=yes;"
    f"{_encrypt_part}"
    f"TrustServerCertificate=yes;"
)

# Directory storing raw uploaded clinical result files
UPLOAD_DIR = os.environ.get("CLINIC_UPLOAD_DIR", os.path.join(BASE_DIR, "uploads"))
os.makedirs(UPLOAD_DIR, exist_ok=True)
