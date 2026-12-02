#!/usr/bin/env python3
# layer: ops | responsibility: VPS entrypoint for wizard-scanner package
"""Run from tools/wizard-scanner: python run.py [--once] [--no-api]"""

from wizard_scanner.__main__ import main

if __name__ == "__main__":
    raise SystemExit(main())
