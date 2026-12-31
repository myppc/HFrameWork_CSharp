"""Read the active scene or status from a local UnityToolkit GameBridge."""
import argparse
import getpass
import http.client
import json
import os
import sys


ENDPOINTS = {
    "scene": "/v1/objects/scene/current",
    "health": "/v1/health",
    "capabilities": "/v1/capabilities",
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("port", type=int, help="Port shown by the GameBridge panel")
    parser.add_argument("query", choices=ENDPOINTS, default="scene", nargs="?")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535:
        parser.error("Port must be in the range 1-65535")
    token = os.environ.get("GAME_BRIDGE_TOKEN") or getpass.getpass("Session token: ")
    if not token or not token.isascii() or not token.isprintable():
        parser.error("Enter the session token from the control panel")
    connection = http.client.HTTPConnection("127.0.0.1", args.port, timeout=8)
    try:
        connection.request("GET", ENDPOINTS[args.query], headers={"X-Game-Bridge-Token": token})
        response = connection.getresponse()
        if response.status != 200:
            print("GameBridge returned HTTP", response.status, file=sys.stderr)
            return 1
        print(json.dumps(json.loads(response.read().decode("utf-8")), indent=2, ensure_ascii=False))
    except (OSError, http.client.HTTPException, ValueError):
        print("Check that Unity is playing, the bridge is running and the port is correct.", file=sys.stderr)
        return 1
    finally:
        connection.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
