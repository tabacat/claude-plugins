// The errors of an agent that mean the connection to the model's API was lost: the user checks the network, not the task.
const LOST = /ECONNREFUSED|ECONNRESET|ECONNABORTED|ETIMEDOUT|ENOTFOUND|EAI_AGAIN|EHOSTUNREACH|ENETUNREACH|Connection refused|Connection error|Unable to connect|fetch failed|socket hang up|No response from API/i;

export const isLostConnection = (error: string | null | undefined): boolean => LOST.test(error ?? "");
