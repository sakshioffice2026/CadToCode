(function () {
    "use strict";

    function showError(form, message) {
        var box = form.querySelector("[data-files-error]");
        if (!box) {
            box = document.createElement("div");
            box.className = "cc-alert cc-alert-error";
            box.setAttribute("role", "alert");
            box.setAttribute("data-files-error", "");
            form.appendChild(box);
        }
        box.textContent = message;
        box.hidden = !message;
    }

    function initUpload() {
        var form = document.querySelector("[data-files-upload]");
        if (!form) {
            return;
        }

        var drop = form.querySelector("[data-files-drop]");
        var input = form.querySelector("[data-files-input]");
        var name = form.querySelector("[data-files-name]");
        var submit = form.querySelector("[data-files-submit]");
        var maxBytes = Number(form.getAttribute("data-max-mb")) * 1024 * 1024;

        function refresh() {
            var file = input.files && input.files[0];
            name.hidden = !file;
            name.textContent = file ? file.name : "";

            var tooLarge = !!file && file.size > maxBytes;
            showError(form, tooLarge ? "The file is larger than the allowed size." : "");
            submit.disabled = tooLarge;
        }

        input.addEventListener("change", refresh);

        ["dragenter", "dragover"].forEach(function (type) {
            drop.addEventListener(type, function (event) {
                event.preventDefault();
                drop.classList.add("is-dragging");
            });
        });

        ["dragleave", "drop"].forEach(function (type) {
            drop.addEventListener(type, function (event) {
                event.preventDefault();
                drop.classList.remove("is-dragging");
            });
        });

        drop.addEventListener("drop", function (event) {
            var files = event.dataTransfer && event.dataTransfer.files;
            if (!files || files.length === 0) {
                return;
            }
            if (files.length > 1) {
                showError(form, "Drop one file at a time.");
                return;
            }
            input.files = files;
            refresh();
        });

        form.addEventListener("submit", function () {
            submit.disabled = true;
            submit.textContent = "Uploading...";
        });
    }

    function initConfirm() {
        var form = document.querySelector("[data-files-confirm]");
        if (!form || form.getAttribute("data-image") !== "true") {
            return;
        }

        var image = form.querySelector("[data-files-image]");
        var overlay = form.querySelector("[data-files-overlay]");
        var rows = Array.prototype.slice.call(form.querySelectorAll("[data-files-dimension]"));
        var points = rows.map(function () { return []; });
        var active = -1;
        var ns = "http://www.w3.org/2000/svg";

        function element(tag, attributes) {
            var node = document.createElementNS(ns, tag);
            Object.keys(attributes).forEach(function (key) {
                node.setAttribute(key, attributes[key]);
            });
            return node;
        }

        function draw() {
            overlay.setAttribute("viewBox", "0 0 " + image.naturalWidth + " " + image.naturalHeight);
            while (overlay.firstChild) {
                overlay.removeChild(overlay.firstChild);
            }

            var radius = Math.max(image.naturalWidth, image.naturalHeight) / 200;

            points.forEach(function (pair) {
                pair.forEach(function (p) {
                    overlay.appendChild(element("circle", { cx: p.x, cy: p.y, r: radius }));
                });
                if (pair.length === 2) {
                    overlay.appendChild(element("line", {
                        x1: pair[0].x, y1: pair[0].y, x2: pair[1].x, y2: pair[1].y
                    }));
                }
            });
        }

        rows.forEach(function (row, index) {
            row.querySelector("[data-files-pick]").addEventListener("click", function () {
                active = index;
                points[index] = [];
                row.querySelector("[data-files-pixel-input]").value = "";
                row.querySelector("[data-files-pixels]").textContent = "Click the first point";
                draw();
            });
        });

        overlay.addEventListener("click", function (event) {
            if (active < 0 || !image.naturalWidth) {
                return;
            }

            var box = image.getBoundingClientRect();
            var pair = points[active];
            pair.push({
                x: (event.clientX - box.left) * image.naturalWidth / box.width,
                y: (event.clientY - box.top) * image.naturalHeight / box.height
            });

            var readout = rows[active].querySelector("[data-files-pixels]");

            if (pair.length === 1) {
                readout.textContent = "Click the second point";
            } else {
                var length = Math.hypot(pair[1].x - pair[0].x, pair[1].y - pair[0].y);
                if (length < 1) {
                    points[active] = [];
                    readout.textContent = "Points are too close. Click the first point";
                } else {
                    rows[active].querySelector("[data-files-pixel-input]").value = length.toFixed(4);
                    readout.textContent = length.toFixed(1) + " px";
                    active = -1;
                }
            }

            draw();
        });

        form.addEventListener("submit", function (event) {
            var complete = rows.every(function (row) {
                return Number(row.querySelector("[data-files-pixel-input]").value) > 0
                    && Number(row.querySelector("[data-files-mm]").value) > 0;
            });

            if (!complete) {
                event.preventDefault();
                showError(form, "Pick both pairs of points and enter both lengths in mm.");
            }
        });
    }

    function initOperations() {
        var root = document.querySelector("[data-ops]");
        if (!root) {
            return;
        }

        var tokenField = root.querySelector("input[name='__RequestVerificationToken']");
        var canRun = root.getAttribute("data-can-run") === "true";
        var fileId = Number(root.getAttribute("data-file-id"));
        var opsUrl = root.getAttribute("data-ops-url");
        var runUrl = root.getAttribute("data-run-url");
        var cancelUrl = root.getAttribute("data-cancel-url");
        var statusUrl = root.getAttribute("data-status-url");

        var errorBox = root.querySelector("[data-ops-error]");
        var form = root.querySelector("[data-ops-form]");
        var select = root.querySelector("[data-ops-select]");
        var inputsBox = root.querySelector("[data-ops-inputs]");
        var runButton = root.querySelector("[data-ops-run]");
        var cancelButton = root.querySelector("[data-ops-cancel]");
        var statusLine = root.querySelector("[data-ops-status]");
        var resultBox = root.querySelector("[data-ops-result]");
        var cardsBox = root.querySelector("[data-ops-cards]");
        var countChip = document.querySelector("[data-ops-count]");
        var idleText = canRun ? "Available" : "View only";

        var operations = [];
        var currentRunId = 0;
        var pollTimer = 0;
        var pollStarted = 0;
        var pollFailures = 0;

        var maxPollMs = 10 * 60 * 1000;

        function token() {
            return tokenField ? tokenField.value : "";
        }

        function setError(message) {
            errorBox.textContent = message || "";
            errorBox.hidden = !message;
        }

        function setStatus(message) {
            if (!statusLine) {
                return;
            }
            statusLine.textContent = message || "";
            statusLine.hidden = !message;
        }

        function clear(node) {
            while (node.firstChild) {
                node.removeChild(node.firstChild);
            }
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

        function post(url, payload) {
            var headers = { "RequestVerificationToken": token() };
            var options = { method: "POST", headers: headers, credentials: "same-origin" };

            if (payload !== undefined) {
                headers["Content-Type"] = "application/json";
                options.body = JSON.stringify(payload);
            }

            return fetch(url, options).then(readJson);
        }

        function get(url) {
            return fetch(url, { credentials: "same-origin", headers: { "Accept": "application/json" } }).then(readJson);
        }

        function currentOperation() {
            var key = select ? select.value : "";
            for (var i = 0; i < operations.length; i++) {
                if (operations[i].key === key) {
                    return operations[i];
                }
            }
            return null;
        }

        function syncSelection() {
            var key = select ? select.value : "";

            if (cardsBox) {
                Array.prototype.forEach.call(cardsBox.children, function (card) {
                    var on = card.getAttribute("data-op-key") === key;
                    card.classList.toggle("selected", on);
                    card.setAttribute("aria-checked", on ? "true" : "false");

                    var state = card.querySelector("[data-op-state]");
                    if (state) {
                        state.textContent = on ? "Selected" : idleText;
                    }
                });
            }

            if (runButton) {
                runButton.disabled = !canRun || !currentOperation();
            }
        }

        function selectOperation(key) {
            select.value = key;
            renderInputs();
            syncSelection();
        }

        function renderCards() {
            if (!cardsBox) {
                return;
            }

            clear(cardsBox);
            operations.forEach(function (operation) {
                var card = document.createElement("button");
                card.type = "button";
                card.className = "cc-op-card";
                card.setAttribute("role", "radio");
                card.setAttribute("aria-checked", "false");
                card.setAttribute("data-op-key", operation.key);
                card.disabled = false;
                card.setAttribute("aria-disabled", canRun ? "false" : "true");

                var name = document.createElement("span");
                name.className = "cc-op-name";
                name.textContent = operation.name;

                var state = document.createElement("span");
                state.className = "cc-op-state";
                state.setAttribute("data-op-state", "");
                state.textContent = idleText;

                card.appendChild(name);
                card.appendChild(state);
                card.addEventListener("click", function () {
                    selectOperation(operation.key);
                });
                cardsBox.appendChild(card);
            });
        }

        function renderInputs() {
            clear(inputsBox);
            var operation = currentOperation();
            if (!operation) {
                var idle = document.createElement("span");
                idle.className = "cc-page-meta";
                idle.textContent = "Select an operation to set its inputs.";
                inputsBox.appendChild(idle);
                return;
            }

            if (operation.inputs.length > 0) {
                var heading = document.createElement("span");
                heading.className = "cc-ops-inputs-label";
                heading.textContent = "Inputs for " + operation.name;
                inputsBox.appendChild(heading);
            }

            operation.inputs.forEach(function (spec) {
                var label = document.createElement("label");
                label.appendChild(document.createTextNode(spec.label));

                var field;
                if (spec.type === "choice") {
                    field = document.createElement("select");
                    (spec.choices || []).forEach(function (choice) {
                        var option = document.createElement("option");
                        option.value = choice;
                        option.textContent = choice;
                        field.appendChild(option);
                    });
                } else {
                    field = document.createElement("input");
                    field.type = spec.type === "number" ? "number" : "text";
                    if (spec.type === "number") {
                        field.min = "0.000001";
                        field.step = "any";
                    }
                }

                field.className = "cc-inline-input";
                field.setAttribute("data-ops-input", spec.key);
                field.required = !!spec.required;
                if (spec.hint) {
                    field.title = spec.hint;
                    field.setAttribute("aria-label", spec.label + ". " + spec.hint);
                }

                label.appendChild(field);
                inputsBox.appendChild(label);

                if (spec.hint) {
                    var hint = document.createElement("span");
                    hint.className = "cc-page-meta";
                    hint.textContent = spec.hint;
                    label.appendChild(hint);
                }
            });
        }

        function setBusy(busy) {
            if (!form) {
                return;
            }
            runButton.disabled = busy || !canRun || !currentOperation();
            select.disabled = busy;
            if (cardsBox) {
                Array.prototype.forEach.call(cardsBox.children, function (card) {
                    card.disabled = busy;
                    card.setAttribute("aria-disabled", canRun ? "false" : "true");
                });
            }
            cancelButton.hidden = !busy;
            cancelButton.disabled = false;
            Array.prototype.forEach.call(inputsBox.querySelectorAll("[data-ops-input]"), function (field) {
                field.disabled = busy;
            });
        }

        function renderResult(data) {
            clear(root.querySelector("[data-ops-result-head]"));
            clear(root.querySelector("[data-ops-result-body]"));
            clear(root.querySelector("[data-ops-result-warnings]"));
            clear(root.querySelector("[data-ops-result-checks]"));

            var result = data.result;
            if (!result || !result.success) {
                resultBox.hidden = true;
                return;
            }

            root.querySelector("[data-ops-result-title]").textContent = data.operation;

            var trust = root.querySelector("[data-ops-result-trust]");
            trust.textContent = data.isVerified ? "Verified" : "Unverified";
            trust.className = "cc-chip " + (data.isVerified ? "cc-files-ok" : "cc-files-warn");

            (result.warnings || []).forEach(function (warning) {
                var note = document.createElement("div");
                note.className = "cc-alert cc-alert-note";
                note.textContent = warning;
                root.querySelector("[data-ops-result-warnings]").appendChild(note);
            });

            var head = root.querySelector("[data-ops-result-head]");
            (result.columns || []).forEach(function (column) {
                var th = document.createElement("th");
                th.textContent = column;
                head.appendChild(th);
            });

            var body = root.querySelector("[data-ops-result-body]");
            (result.rows || []).forEach(function (row) {
                var tr = document.createElement("tr");
                row.forEach(function (value) {
                    var td = document.createElement("td");
                    td.textContent = value;
                    tr.appendChild(td);
                });
                body.appendChild(tr);
            });

            var checks = root.querySelector("[data-ops-result-checks]");
            (result.checks || []).forEach(function (check) {
                var li = document.createElement("li");
                li.textContent = (check.passed ? "Pass: " : "Check: ") + check.name + (check.detail ? " (" + check.detail + ")" : "");
                checks.appendChild(li);
            });

            [
                ["[data-ops-download]", data.downloadUrl],
                ["[data-ops-viewer]", data.viewerUrl],
                ["[data-ops-convert]", data.convertUrl]
            ].forEach(function (pair) {
                var link = root.querySelector(pair[0]);
                if (pair[1]) {
                    link.href = pair[1];
                    link.hidden = false;
                } else {
                    link.removeAttribute("href");
                    link.hidden = true;
                }
            });

            resultBox.hidden = false;
        }

        function stopPolling() {
            if (pollTimer) {
                window.clearTimeout(pollTimer);
                pollTimer = 0;
            }
        }

        function finish(data) {
            stopPolling();
            currentRunId = 0;
            setBusy(false);

            if (data.status === "Done") {
                setStatus("Finished.");
                renderResult(data);
            } else if (data.status === "Cancelled") {
                setStatus("Cancelled.");
                resultBox.hidden = true;
            } else {
                setStatus("");
                resultBox.hidden = true;
                setError(data.error || "The operation failed.");
            }
        }

        function poll() {
            if (!currentRunId) {
                return;
            }

            if (Date.now() - pollStarted > maxPollMs) {
                stopPolling();
                setBusy(false);
                currentRunId = 0;
                setStatus("");
                setError("The run is taking too long to report. Check History for its result.");
                return;
            }

            get(statusUrl + "?runId=" + encodeURIComponent(currentRunId)).then(function (response) {
                if (!response.ok || !response.body) {
                    throw new Error("status");
                }

                pollFailures = 0;
                var data = response.body;

                if (data.finished) {
                    finish(data);
                    return;
                }

                setStatus(data.status === "Running" ? "Running..." : "Waiting in the queue...");
                pollTimer = window.setTimeout(poll, 1500);
            }).catch(function () {
                pollFailures += 1;
                if (pollFailures >= 5) {
                    stopPolling();
                    setBusy(false);
                    currentRunId = 0;
                    setStatus("");
                    setError("The status of the run could not be read. Check History for its result.");
                    return;
                }
                pollTimer = window.setTimeout(poll, 3000);
            });
        }

        function follow(runId) {
            currentRunId = runId;
            pollStarted = Date.now();
            pollFailures = 0;
            setBusy(true);
            stopPolling();
            poll();
        }

        function collectParameters() {
            var parameters = {};
            Array.prototype.forEach.call(inputsBox.querySelectorAll("[data-ops-input]"), function (field) {
                var value = (field.value || "").trim();
                if (value) {
                    parameters[field.getAttribute("data-ops-input")] = value;
                }
            });
            return parameters;
        }

        function showLatestRun(runs) {
            if (!runs || runs.length === 0) {
                return;
            }

            var latest = runs[0];
            get(statusUrl + "?runId=" + encodeURIComponent(latest.runId)).then(function (response) {
                if (!response.ok || !response.body) {
                    return;
                }

                if (!response.body.finished) {
                    if (canRun) {
                        follow(latest.runId);
                    }
                    return;
                }

                if (response.body.status === "Done") {
                    renderResult(response.body);
                } else if (response.body.status === "Failed") {
                    setError(response.body.error || "The latest operation failed.");
                } else if (response.body.status === "Cancelled") {
                    setStatus("The latest operation was cancelled.");
                }
            });
        }

        if (form) {
            form.addEventListener("submit", function (event) {
                event.preventDefault();
                setError("");

                var operation = currentOperation();
                if (!operation || !canRun) {
                    return;
                }

                runButton.disabled = true;
                resultBox.hidden = true;
                setStatus("Starting...");

                post(runUrl, {
                    fileId: fileId,
                    operation: operation.key,
                    parameters: collectParameters()
                }).then(function (response) {
                    if (!response.ok || !response.body || !response.body.runId) {
                        runButton.disabled = false;
                        setStatus("");
                        setError((response.body && response.body.error) || "The run could not be started.");
                        return;
                    }

                    follow(response.body.runId);
                }).catch(function () {
                    runButton.disabled = false;
                    setStatus("");
                    setError("The run could not be started.");
                });
            });

            select.addEventListener("change", function () {
                renderInputs();
                syncSelection();
            });

            cancelButton.addEventListener("click", function () {
                if (!currentRunId) {
                    return;
                }

                cancelButton.disabled = true;
                setStatus("Cancelling...");

                post(cancelUrl + "?runId=" + encodeURIComponent(currentRunId))
                    .then(function (response) {
                        if (!response.ok) {
                            cancelButton.disabled = false;
                            setError((response.body && response.body.error)
                                || "The run could not be cancelled.");
                            return;
                        }

                        setError("");
                    })
                    .catch(function () {
                        cancelButton.disabled = false;
                        setError("The cancellation request could not be completed. Check the run status.");
                    });
            });
        }

        get(opsUrl).then(function (response) {
            if (!response.ok || !response.body) {
                throw new Error("operations");
            }

            operations = response.body.operations || [];

            if (countChip && operations.length > 0) {
                countChip.textContent = operations.length + (operations.length === 1
                    ? " operation fits this file"
                    : " operations fit this file");
                countChip.hidden = false;
            }

            if (form && operations.length > 0) {
                var placeholder = document.createElement("option");
                placeholder.value = "";
                placeholder.textContent = "Choose an operation";
                select.appendChild(placeholder);

                operations.forEach(function (operation) {
                    var option = document.createElement("option");
                    option.value = operation.key;
                    option.textContent = operation.name;
                    select.appendChild(option);
                });

                select.value = "";
                renderCards();
                renderInputs();
                syncSelection();
                form.hidden = false;
            } else if (form && canRun) {
                setError("No operations are available for this file.");
            }

            showLatestRun(response.body.runs);
        }).catch(function () {
            setError("The operations could not be loaded.");
        });
    }

    initUpload();
    initConfirm();
    initOperations();
})();   