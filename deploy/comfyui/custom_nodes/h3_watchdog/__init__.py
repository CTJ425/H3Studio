"""H3 Studio watchdog for ComfyUI on Intel XPU.

After a Level Zero resource error (UR_RESULT_ERROR_OUT_OF_RESOURCES and similar), the XPU context in
this process is left broken: the next job hangs or fails. Recovery needs a fresh process, so once such an
error has been reported to the client, this exits the process and Docker (restart: unless-stopped)
starts ComfyUI again.

Also serves GET /h3studio/boot with an ID that changes on every start, so SwarmUI can tell that ComfyUI
restarted and drop its stale websockets.
"""
import logging
import os
import threading
import uuid

import execution
from aiohttp import web
from server import PromptServer

BOOT_ID = uuid.uuid4().hex
EXIT_DELAY_SECONDS = 3
EXIT_CODE = 75
FATAL_MARKERS = (
    "UR_RESULT_ERROR_OUT_OF_RESOURCES",
    "UR_RESULT_ERROR_DEVICE_LOST",
    "level_zero backend failed",
)
_LOG = logging.getLogger("h3_watchdog")


@PromptServer.instance.routes.get("/h3studio/boot")
async def boot_id(request):
    return web.json_response({"boot_id": BOOT_ID})


@PromptServer.instance.routes.post("/h3studio/restart")
async def restart(request):
    """Fresh-process restart, used by SwarmUI when switching model families (unloading alone does not undo
    Level Zero fragmentation). Local callers only, and refused while a prompt is queued or running."""
    if request.remote not in ("127.0.0.1", "::1"):
        return web.json_response({"restarting": False, "reason": "local callers only"}, status=403)
    running, pending = PromptServer.instance.prompt_queue.get_current_queue()
    if running or pending:
        return web.json_response({"restarting": False, "reason": "busy"}, status=409)
    _LOG.warning("[h3_watchdog] restart requested by %s; exiting so Docker restarts ComfyUI.", request.remote)
    threading.Timer(1, os._exit, [EXIT_CODE]).start()
    return web.json_response({"restarting": True, "boot_id": BOOT_ID})


def _is_fatal(error, ex):
    text = f"{ex} {(error or {}).get('exception_message', '') if isinstance(error, dict) else error}"
    return any(marker in text for marker in FATAL_MARKERS)


_original_handle_execution_error = execution.PromptExecutor.handle_execution_error


def _handle_execution_error(self, prompt_id, prompt, current_outputs, executed, error, ex):
    # Report the error to the client first, then exit so the queue does not run on a broken XPU context.
    _original_handle_execution_error(self, prompt_id, prompt, current_outputs, executed, error, ex)
    if _is_fatal(error, ex):
        _LOG.error("[h3_watchdog] XPU context broken (%s); exiting in %ss so Docker restarts ComfyUI.", ex, EXIT_DELAY_SECONDS)
        threading.Timer(EXIT_DELAY_SECONDS, os._exit, [EXIT_CODE]).start()


execution.PromptExecutor.handle_execution_error = _handle_execution_error
_LOG.info("[h3_watchdog] active, boot id %s", BOOT_ID)

NODE_CLASS_MAPPINGS = {}
NODE_DISPLAY_NAME_MAPPINGS = {}
