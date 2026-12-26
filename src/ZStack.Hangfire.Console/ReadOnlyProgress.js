// Hangfire.Console 2.0.0 从批量操作复选框获取任务 ID。只读列表没有复选框，复用原生轮询与防伪机制。
window.addEventListener("load", function () {
    window.jQuery(function bindReadOnlyProgress($) {
        const path = window.location.pathname;
        const hangfire = window.Hangfire;
        const poller = hangfire?.page?._jobProgressPoller;
        if (!path.endsWith("/jobs/processing") || !Array.isArray(poller?._jobIds) ||
            poller._jobIds.length || !poller._jobsProgress || typeof poller.start !== "function" ||
            typeof hangfire.JobProgress !== "function" || document.querySelector('.js-jobs-list-row input[name="jobs[]"]')) {
            return;
        }

        const prefix = path.replace(/processing$/, "details/");
        for (const row of document.querySelectorAll(".js-jobs-list-row")) {
            const link = row.querySelector("a[href]");
            if (!link || link.origin !== window.location.origin || !link.pathname.startsWith(prefix)) {
                continue;
            }

            const id = link.pathname.slice(prefix.length);
            if (/^[A-Za-z0-9_-]+$/.test(id) && !(id in poller._jobsProgress)) {
                poller._jobsProgress[id] = new hangfire.JobProgress($(row));
                poller._jobIds.push(id);
            }
        }
        if (poller._jobIds.length) {
            poller.start();
        }
    });
}, { once: true });
