FROM python:3.12.14-slim-bookworm@sha256:392307d22300de8b5986851a12d9176dfc0fc073e65bf6523ebd7dcbeb23564e

# Setup/build only. Runtime is read-only, non-root and --network none.
RUN apt-get update && apt-get install -y --no-install-recommends libgl1 libglib2.0-0 libgomp1 && rm -rf /var/lib/apt/lists/*
COPY .packages/linux/ /wheels/
COPY requirements-worker.lock /requirements.lock
RUN python -m pip install --no-cache-dir --no-index --find-links=/wheels --require-hashes --only-binary=:all: -r /requirements.lock && rm -rf /wheels && python -m pip check
RUN useradd --uid 10001 --no-create-home --shell /usr/sbin/nologin ocr
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 PYTHONPATH=/app:/u9 HOME=/work TMPDIR=/work XDG_CACHE_HOME=/work/cache
ENV PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK=True HF_HUB_OFFLINE=1 HF_HUB_DISABLE_TELEMETRY=1 MODELSCOPE_OFFLINE=1 OTEL_SDK_DISABLED=true
ENV OMP_NUM_THREADS=2 OPENBLAS_NUM_THREADS=1 GLOG_minloglevel=3 FLAGS_call_stack_level=0
USER 10001:10001
WORKDIR /work
ENTRYPOINT ["python", "-B", "/app/lab_ocr_service/worker.py"]
