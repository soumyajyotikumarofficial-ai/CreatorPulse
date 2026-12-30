"""Loopback-only development entry point. Never log environment or requests."""
import sys


def main(port):
    print("Loading Uvicorn", flush=True)
    import uvicorn
    print("Loading FastAPI and request schemas", flush=True)
    from app.main import app, _graph
    _graph()
    print("Binding internal HTTP service", flush=True)
    uvicorn.run(app, host="127.0.0.1", port=port, access_log=False,
                ws="none", http="h11", loop="asyncio", log_level="warning")


if __name__ == "__main__":
    main(int(sys.argv[1]))
