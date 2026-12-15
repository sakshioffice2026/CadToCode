(function () {
    "use strict";

    function initConvert() {
        var form = document.querySelector("[data-convert-form]");
        if (!form) {
            return;
        }

        var target = form.querySelector("[data-convert-target]");
        var submit = form.querySelector("[data-convert-submit]");
        var errorBox = form.querySelector("[data-convert-error]");

        function showError(message) {
            if (!errorBox) {
                errorBox = document.createElement("div");
                errorBox.className = "cc-alert cc-alert-error";
                errorBox.setAttribute("role", "alert");
                form.insertBefore(errorBox, form.firstChild);
            }

            errorBox.textContent = message || "";
            errorBox.hidden = !message;
        }

        if (!target || !submit) {
            return;
        }

        target.addEventListener("change", function () {
            showError("");
            submit.disabled = !target.value;
        });

        form.addEventListener("submit", function (event) {
            showError("");

            if (!target.value) {
                event.preventDefault();
                showError("Choose an output format before starting the conversion.");
                target.focus();
                return;
            }

            submit.disabled = true;
            submit.textContent = "Starting conversion...";
        });

        submit.disabled = !target.value;
    }

    function initRun() {
        var root = document.querySelector("[data-convert-run]");
        if (!root) {
            return;
        }

        var tokenField = document.querySelector("input[name='__RequestVerificationToken']");
        var statusUrl = root.getAttribute("data-status-url");
        var cancelUrl = root.getAttribute("data-cancel-url");

        var statusLine = root.querySelector("[data-convert-status]");
        var errorBox = root.querySelector("[data-convert-run-error]");
        var cancelButton = root.querySelector("[data-convert-cancel]");
        var trustChip = root.querySelector("[data-convert-trust]");
        var resultBox = root.querySelector("[data-convert-result]");
        var downloadLink = root.querySelector("[data-convert-download]");

        var pollTimer = 0;
        var pollStarted = 0;
        var pollFailures = 0;
        var maxPollMs = 10 * 60 * 1000;

        function token() {
            return tokenField ? tokenField.value : "";
        }

        function setText(selector, value) {
            var node = root.querySelector(selector);
            if (node) {
                node.textContent = value;
            }
        }

        function clear(node) {
            while (node.firstChild) {
                node.removeChild(node.firstChild);
            }
        }

        function setStatus(message) {
            statusLine.textContent = message || "";
            statusLine.hidden = !message;
        }

        function setError(message) {
            errorBox.textContent = message || "";
            errorBox.hidden = !message;
        }

        function readJson(response) {
            return response.text().then(function (text) {
                var body = null;
                try {
                    body = text ? JSON.parse(text) : null;
                } catch (e) {
                    body = null;
                }
                return { ok: response.ok, status: response.status, body: body };
            });
        }

        function stopPolling() {
            if (pollTimer) {
                window.clearTimeout(pollTimer);
                pollTimer = 0;
            }
        }

        function renderResult(data) {
            var result = data.result;
            if (!result || !result.success) {
                setError((result && result.errorMessage) || data.error || "The conversion failed.");
                return;
            }

            trustChip.textContent = data.isVerified ? "Verified" : "Unverified";
            trustChip.className = "cc-chip " + (data.isVerified ? "cc-files-ok" : "cc-files-warn");
            trustChip.hidden = false;

            var loss = result.lossReport;
            if (loss) {
                setText("[data-convert-summary]", loss.summary || "");
                setText("[data-convert-source-count]", String(loss.sourceEntityCount));
                setText("[data-convert-output-count]", String(loss.outputEntityCount));
                setText("[data-convert-dropped-count]", String(loss.droppedEntityCount));
                setText(
                    "[data-convert-deviation]",
                    loss.isVerified
                        ? Number(loss.maximumDeviationMillimeters).toFixed(4) + " mm (tolerance "
                        + Number(loss.toleranceMillimeters).toFixed(4) + " mm)"
                        : "Not measured");

                var hasScale = loss.scaleErrorPercent !== null && loss.scaleErrorPercent !== undefined;
                root.querySelector("[data-convert-scale-label]").hidden = !hasScale;
                root.querySelector("[data-convert-scale]").hidden = !hasScale;
                if (hasScale) {
                    setText("[data-convert-scale]", Number(loss.scaleErrorPercent).toFixed(2) + " %");
                }

                var unsupported = root.querySelector("[data-convert-unsupported]");
                clear(unsupported);
                (loss.unsupportedFeatures || []).forEach(function (feature) {
                    var item = document.createElement("li");
                    item.textContent = "Not carried over: " + feature;
                    unsupported.appendChild(item);
                });
            }

            var warnings = root.querySelector("[data-convert-warnings]");
            clear(warnings);
            var warningList = (result.warnings || []).concat(loss && loss.warnings ? loss.warnings : []);
            warningList.filter(function (warning, index) {
                return warningList.indexOf(warning) === index;
            }).forEach(function (warning) {
                var note = document.createElement("div");
                note.className = "cc-alert cc-alert-note";
                note.textContent = warning;
                warnings.appendChild(note);
            });

            if (data.downloadUrl) {
                downloadLink.href = data.downloadUrl;
                downloadLink.hidden = false;
            }

            resultBox.hidden = false;
        }

        function finish(data) {
            stopPolling();
            cancelButton.hidden = true;

            if (data.status === "Done") {
                setStatus("Finished.");
                renderResult(data);
            } else if (data.status === "Cancelled") {
                setStatus("Cancelled.");
            } else {
                setStatus("");
                setError(data.error || "The conversion failed.");
            }
        }

        function poll() {
            if (Date.now() - pollStarted > maxPollMs) {
                stopPolling();
                cancelButton.hidden = true;
                setStatus("");
                setError("The conversion is taking too long to report. Check History for its result.");
                return;
            }

            fetch(statusUrl, { credentials: "same-origin", headers: { "Accept": "application/json" } })
                .then(readJson)
                .then(function (response) {
                    if (!response.ok || !response.body) {
                        throw new Error("status");
                    }

                    pollFailures = 0;
                    var data = response.body;

                    if (data.finished) {
                        finish(data);
                        return;
                    }

                    setStatus(data.status === "Running" ? "Converting..." : "Waiting in the queue...");
                    pollTimer = window.setTimeout(poll, 1500);
                })
                .catch(function () {
                    pollFailures += 1;
                    if (pollFailures >= 5) {
                        stopPolling();
                        cancelButton.hidden = true;
                        setStatus("");
                        setError("The status of the conversion could not be read. Check History for its result.");
                        return;
                    }
                    pollTimer = window.setTimeout(poll, 3000);
                });
        }

        cancelButton.addEventListener("click", function () {
            cancelButton.disabled = true;
            setStatus("Cancelling...");

            fetch(cancelUrl, {
                method: "POST",
                credentials: "same-origin",
                headers: { "RequestVerificationToken": token() }
            }).then(readJson).then(function (response) {
                if (!response.ok) {
                    cancelButton.disabled = false;
                    setError((response.body && response.body.error) || "The conversion could not be cancelled.");
                }
            }).catch(function () {
                cancelButton.disabled = false;
                setError("The conversion could not be cancelled.");
            });
        });

        pollStarted = Date.now();
        poll();
    }

    function init() {
        initConvert();
        initRun();
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", init);
    } else {
        init();
    }
})();